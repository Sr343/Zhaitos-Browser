using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal enum ExtensionCompatibility { Compatible, Partial, Incompatible, Unknown }

internal sealed record ExtensionHostReport(
    string Id, string Name, string Version, int ManifestVersion, string Folder,
    string[] Permissions, string[] HostPermissions, string? ServiceWorker,
    string? Popup, string? Options, string? SidePanel, string[] ContentScripts,
    ExtensionCompatibility Compatibility, string[] Warnings)
{
    public string Badge => Compatibility switch
    {
        ExtensionCompatibility.Compatible => "COMPATIBLE",
        ExtensionCompatibility.Partial => "PARCIAL",
        ExtensionCompatibility.Incompatible => "INCOMPATIBLE",
        _ => "SIN VERIFICAR"
    };
}

internal static class ExtensionHost
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    { "storage", "tabs", "activeTab", "scripting", "contextMenus", "notifications", "alarms", "webNavigation", "declarativeNetRequest", "declarativeNetRequestWithHostAccess" };
    private static readonly HashSet<string> Partial = new(StringComparer.OrdinalIgnoreCase)
    { "proxy", "webRequest", "webRequestBlocking", "cookies", "downloads", "clipboardRead", "clipboardWrite", "identity", "unlimitedStorage" };
    private static readonly HashSet<string> Unsupported = new(StringComparer.OrdinalIgnoreCase)
    { "nativeMessaging", "debugger", "management", "enterprise.deviceAttributes", "vpnProvider" };

    public static ExtensionHostReport Inspect(CoreWebView2BrowserExtension ext)
    {
        string? folder = ExtensionManager.FindInstalledFolder(ext);
        if (folder == null) return new(ext.Id, ext.Name, "?", 0, "", [], [], null, null, null, null, [], ExtensionCompatibility.Unknown, ["No se localizó la carpeta instalada."]);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            var r = doc.RootElement;
            string version = Text(r, "version");
            int mv = r.TryGetProperty("manifest_version", out var m) && m.TryGetInt32(out int n) ? n : 0;
            string[] permissions = Array(r, "permissions");
            string[] hosts = Array(r, "host_permissions");
            string? worker = Nested(r, "background", "service_worker");
            string? popup = Nested(r, "action", "default_popup");
            string? options = Nested(r, "options_ui", "page") ?? TextOrNull(r, "options_page");
            string? side = Nested(r, "side_panel", "default_path");
            string[] scripts = ContentScripts(r);
            var warnings = new List<string>();
            if (mv != 3) warnings.Add("Manifest distinto de V3.");
            if (!string.IsNullOrWhiteSpace(worker)) warnings.Add("Usa service worker; WebView2 debe mantener su contexto de fondo correctamente.");
            foreach (string p in permissions)
            {
                if (Unsupported.Contains(p)) warnings.Add($"API no compatible o no administrable: {p}");
                else if (Partial.Contains(p)) warnings.Add($"API requiere prueba real en WebView2: {p}");
                else if (!Known.Contains(p)) warnings.Add($"API sin verificar: {p}");
            }
            if (hosts.Any(x => x is "<all_urls>" or "*://*/*")) warnings.Add("Puede acceder a todos los sitios.");
            ExtensionCompatibility compatibility = warnings.Any(x => x.StartsWith("API no compatible")) ? ExtensionCompatibility.Incompatible
                : warnings.Count > 0 ? ExtensionCompatibility.Partial : ExtensionCompatibility.Compatible;
            return new(ext.Id, ext.Name, version, mv, folder, permissions, hosts, worker, popup, options, side, scripts, compatibility, warnings.ToArray());
        }
        catch (Exception ex)
        {
            Program.Log(ex); return new(ext.Id, ext.Name, "?", 0, folder, [], [], null, null, null, null, [], ExtensionCompatibility.Unknown, [ex.Message]);
        }
    }

    public static string Details(ExtensionHostReport r)
    {
        string perms = r.Permissions.Length == 0 ? "—" : string.Join("\r\n", r.Permissions.Select(x => "• " + x + " · " + ExtensionValidator.Explain(x)));
        string hosts = r.HostPermissions.Length == 0 ? "—" : string.Join("\r\n", r.HostPermissions.Select(x => "• " + x));
        string warnings = r.Warnings.Length == 0 ? "Sin advertencias estáticas." : string.Join("\r\n", r.Warnings.Select(x => "• " + x));
        return $"{r.Name}\r\nCOMPATIBILIDAD: {r.Badge}\r\nID: {r.Id}\r\nVERSIÓN: {r.Version}\r\nMANIFEST: V{r.ManifestVersion}\r\n\r\nSERVICE WORKER: {r.ServiceWorker ?? "—"}\r\nPOPUP: {r.Popup ?? "—"}\r\nOPCIONES: {r.Options ?? "—"}\r\nSIDE PANEL: {r.SidePanel ?? "—"}\r\nCONTENT SCRIPTS: {r.ContentScripts.Length}\r\n\r\nPERMISOS\r\n{perms}\r\n\r\nHOSTS\r\n{hosts}\r\n\r\nDIAGNÓSTICO\r\n{warnings}";
    }

    private static string Text(JsonElement r, string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static string? TextOrNull(JsonElement r, string n) { string x = Text(r, n); return x.Length == 0 ? null : x; }
    private static string? Nested(JsonElement r, string a, string b) => r.TryGetProperty(a, out var x) && x.ValueKind == JsonValueKind.Object ? TextOrNull(x, b) : null;
    private static string[] Array(JsonElement r, string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : [];
    private static string[] ContentScripts(JsonElement r)
    {
        if (!r.TryGetProperty("content_scripts", out var cs) || cs.ValueKind != JsonValueKind.Array) return [];
        return cs.EnumerateArray().SelectMany(x => x.TryGetProperty("js", out var js) && js.ValueKind == JsonValueKind.Array ? js.EnumerateArray().Select(v => v.GetString() ?? "") : []).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
