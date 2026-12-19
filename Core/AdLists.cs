// Zhaid Browser - Listas de filtros: descarga, actualización y carga del motor de bloqueo (ver AdEngine).
// Las listas son las que Brave usa por defecto (EasyList, EasyPrivacy, uBlock Origin y las propias de Brave).
using System.Text;

namespace ZhaidBrowser;

internal sealed record AdListSource(string File, string Title, string Url);

internal static class AdLists
{
    public static readonly AdListSource[] Sources =
    {
        new("easylist.txt", "EasyList", "https://easylist.to/easylist/easylist.txt"),
        new("easyprivacy.txt", "EasyPrivacy", "https://easylist.to/easylist/easyprivacy.txt"),
        new("easylist-spanish.txt", "EasyList Spanish", "https://easylist-downloads.adblockplus.org/easylistspanish.txt"),
        new("ubo-filters.txt", "uBlock Origin · filtros", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters.txt"),
        new("ubo-filters-2020.txt", "uBlock Origin · 2020", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters-2020.txt"),
        new("ubo-filters-2021.txt", "uBlock Origin · 2021", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters-2021.txt"),
        new("ubo-filters-2022.txt", "uBlock Origin · 2022", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters-2022.txt"),
        new("ubo-filters-2023.txt", "uBlock Origin · 2023", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters-2023.txt"),
        new("ubo-filters-2024.txt", "uBlock Origin · 2024", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters-2024.txt"),
        new("ubo-filters-2025.txt", "uBlock Origin · 2025", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters-2025.txt"),
        new("ubo-filters-2026.txt", "uBlock Origin · 2026", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters-2026.txt"),
        new("ubo-filters-general.txt", "uBlock Origin · general", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters-general.txt"),
        new("ubo-privacy.txt", "uBlock Origin · privacidad", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/privacy.txt"),
        new("ubo-badware.txt", "uBlock Origin · malware", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/badware.txt"),
        new("ubo-unbreak.txt", "uBlock Origin · arreglos", "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/unbreak.txt"),
        new("brave-unbreak.txt", "Brave · arreglos", "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-unbreak.txt"),
        new("brave-specific.txt", "Brave · específicas", "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-specific.txt"),
        new("brave-firstparty.txt", "Brave · primera parte", "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-firstparty.txt"),
        new("brave-firstparty-cname.txt", "Brave · CNAME", "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-firstparty-cname.txt")
    };

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly SemaphoreSlim UpdateGate = new(1, 1);
    private static volatile AdEngine? _engine;

    public static AdEngine? Engine => _engine;
    public static string Dir => Path.Combine(Paths.Data, "Lists");
    public static string MyFile => Path.Combine(Dir, "mis-filtros.txt");
    public static string Status { get; private set; } = "cargando listas...";
    public static int FilesLoaded { get; private set; }

    public static DateTime? LastUpdate
    {
        get
        {
            try
            {
                var times = Sources.Select(s => Path.Combine(Dir, s.File)).Where(File.Exists).Select(File.GetLastWriteTime).ToList();
                return times.Count == 0 ? null : times.Max();
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Al arrancar: carga lo que haya en disco y, si hace falta, actualiza en segundo plano.</summary>
    public static async Task StartAsync()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            EnsureMyFile();
            await Task.Run(Reload).ConfigureAwait(false);
            await UpdateAsync(false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Status = "error al cargar las listas";
        }
    }

    private static void EnsureMyFile()
    {
        if (File.Exists(MyFile)) return;
        File.WriteAllText(MyFile,
            "! Mis filtros de Zhaid Browser (sintaxis de uBlock Origin / Brave).\n" +
            "! Una regla por línea. Ejemplos:\n" +
            "!   ||anuncios.ejemplo.com^                bloquea un dominio\n" +
            "!   ||ejemplo.com/banner/*$image            bloquea imágenes de una ruta\n" +
            "!   ejemplo.com##.caja-publicidad           oculta un elemento en una web\n" +
            "!   @@||ejemplo.com^$document              desactiva el bloqueo en esa web\n" +
            "! Después de editar, pulsa ESCUDO > Listas para recargar.\n", new UTF8Encoding(false));
    }

    /// <summary>Reconstruye el motor con las listas que haya en disco.</summary>
    /// <summary>Fase 12 · Lee las listas ya descargadas sin construir ni publicar el motor (solo RustBench).</summary>
    internal static List<string> ReadCachedTexts()
    {
        var texts = new List<string>();
        foreach (var path in Sources.Select(s => Path.Combine(Dir, s.File)).Append(MyFile))
            try { if (File.Exists(path)) texts.Add(File.ReadAllText(path)); } catch (Exception ex) { Program.Log(ex); }
        return texts;
    }

    public static void Reload()
    {
        Gate.Wait();
        try
        {
            var texts = new List<string>();
            int files = 0;
            foreach (var s in Sources)
            {
                string path = Path.Combine(Dir, s.File);
                if (!File.Exists(path)) continue;
                try
                {
                    texts.Add(File.ReadAllText(path));
                    files++;
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                }
            }
            try
            {
                if (File.Exists(MyFile)) texts.Add(File.ReadAllText(MyFile));
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }

            if (texts.Count == 0)
            {
                _engine = null;
                FilesLoaded = 0;
                Status = "sin listas todavía (se están descargando)";
                return;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var engine = AdEngine.Build(texts);
            _engine = engine;
            FilesLoaded = files;
            Status = $"{engine.NetCount:N0} reglas de red · {engine.CosmeticCount:N0} cosméticas · {engine.ScriptletCount:N0} scriptlets · {engine.ProceduralCount:N0} procedurales · {files} listas · motor {engine.NetBackend} · {sw.Elapsed.TotalSeconds:0.0} s";
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Status = "error al construir el motor: " + ex.Message;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Descarga las listas que falten o tengan más de 3 días (o todas si 'force'). Devuelve cuántas se actualizaron.</summary>
    public static async Task<int> UpdateAsync(bool force)
    {
        await UpdateGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Dir);
            int updated = 0;
            foreach (var source in Sources)
            {
                string path = Path.Combine(Dir, source.File);
                if (!force && File.Exists(path) && DateTime.Now - File.GetLastWriteTime(path) < TimeSpan.FromDays(3)) continue;
                string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, source.Url);
                    using var resp = await LibNet.SendAsync(req).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) continue;
                    if (resp.Content.Headers.ContentLength is long declared && declared > 25_000_000)
                        throw new InvalidOperationException("La lista supera el límite de 25 MB");
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (text.Length > 25_000_000) throw new InvalidOperationException("La lista supera el límite de 25 MB");
                    if (text.Length < 200 || text.TrimStart().StartsWith("<", StringComparison.Ordinal)) continue;
                    await File.WriteAllTextAsync(tmp, text, new UTF8Encoding(false)).ConfigureAwait(false);
                    File.Move(tmp, path, true);
                    updated++;
                }
                catch (OperationCanceledException)
                {
                    // Red lenta o cierre: no es corrupción interna.
                }
                catch (Exception ex)
                {
                    Program.Log(new InvalidOperationException("No se pudo descargar la lista " + source.Title + ": " + ex.Message, ex));
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }

            if (updated > 0 || _engine == null) await Task.Run(Reload).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            UpdateGate.Release();
        }
    }
}

/// <summary>Recursos neutros con los que se sustituye lo bloqueado cuando la regla lo pide (redirect=...).</summary>
internal static class AdResources
{
    private static readonly byte[] Gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    public static bool TryGet(string? name, out byte[] data, out string type)
    {
        data = Array.Empty<byte>();
        type = "text/plain";
        if (string.IsNullOrEmpty(name)) return false;
        string n = name.Trim().ToLowerInvariant();
        switch (n)
        {
            case "noopjs": case "noop.js":
                data = Utf8("(function(){})();"); type = "application/javascript"; return true;
            case "noopcss": case "noop.css":
                data = Utf8(""); type = "text/css"; return true;
            case "noop.txt": case "nooptext":
                data = Utf8(""); type = "text/plain"; return true;
            case "noop.html": case "noopframe":
                data = Utf8("<!doctype html><title></title>"); type = "text/html"; return true;
            case "1x1.gif": case "1x1-transparent.gif": case "32x32.png": case "2x2.png": case "3x2.png":
                if (n.EndsWith(".gif", StringComparison.Ordinal)) { data = Gif; type = "image/gif"; }
                else { data = Png; type = "image/png"; }
                return true;
            case "google-analytics_ga.js": case "googletagmanager_gtm.js": case "googletagservices_gpt.js":
            case "googlesyndication_adsbygoogle.js": case "google-analytics.com/analytics.js":
                data = Utf8(
                    "(function(){var f=function(){};var ga=function(){};ga.create=function(){return{get:f,set:f,send:f}};" +
                    "ga.getByName=ga.create;ga.getAll=function(){return[]};ga.remove=f;window.ga=window.ga||ga;" +
                    "window.dataLayer=window.dataLayer||[];window.gtag=window.gtag||f;window.adsbygoogle=window.adsbygoogle||{push:f,loaded:true};" +
                    "window.googletag=window.googletag||{cmd:[],apiReady:true,pubads:function(){return{}},enableServices:f,defineSlot:function(){return null},display:f};})();");
                type = "application/javascript";
                return true;
            default:
                return false;
        }
    }
}
