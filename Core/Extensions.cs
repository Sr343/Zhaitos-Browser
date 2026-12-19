using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal sealed record ExtensionManifestInfo(string Name, string Version, int ManifestVersion, string Description, string[] Permissions, string[] HostPermissions, string Folder);

internal static class ExtensionValidator
{
    public static ExtensionManifestInfo Validate(string folder)
    {
        string root = Path.GetFullPath(folder);
        string manifest = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifest)) throw new InvalidDataException("La carpeta no contiene manifest.json.");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
        var r = doc.RootElement;
        string name = Read(r, "name");
        string version = Read(r, "version");
        int mv = r.TryGetProperty("manifest_version", out var m) ? m.GetInt32() : 0;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(version)) throw new InvalidDataException("El manifiesto no incluye nombre o versión.");
        if (mv != 3) throw new InvalidDataException($"Zhaitos V127 admite inicialmente Manifest V3. Esta extensión usa Manifest V{mv}.");
        return new(name, version, mv, Read(r, "description"), Array(r, "permissions"), Array(r, "host_permissions"), root);
    }
    private static string Read(JsonElement r, string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static string[] Array(JsonElement r, string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : [];
    public static string Explain(string permission) => permission switch
    {
        "proxy" => "Puede cambiar cómo Zhaitos se conecta a Internet.",
        "tabs" => "Puede consultar información de las pestañas.",
        "webRequest" => "Puede observar solicitudes realizadas durante la navegación.",
        "webRequestAuthProvider" => "Puede responder a solicitudes de autenticación de red.",
        "scripting" => "Puede ejecutar código en páginas autorizadas.",
        "privacy" => "Puede cambiar opciones de privacidad compatibles.",
        "storage" => "Puede guardar configuración en el perfil de Zhaitos.",
        "notifications" => "Puede mostrar notificaciones.",
        "declarativeNetRequestWithHostAccess" => "Puede aplicar reglas a solicitudes de sitios autorizados.",
        _ => permission
    };
}

internal static class ExtensionManager
{
    private static readonly object ProfileGate = new();
    private static readonly SemaphoreSlim InstallGate = new(1, 1);
    private static CoreWebView2Profile? _profile;
    private static bool _profilePersistent;

    public static bool IsReady
    {
        get
        {
            lock (ProfileGate)
            {
                if (_profile == null) return false;
                try
                {
                    _ = _profile.ProfileName;
                    return true;
                }
                catch
                {
                    _profile = null;
                    _profilePersistent = false;
                    return false;
                }
            }
        }
    }

    public static bool HasPersistentProfile
    {
        get
        {
            lock (ProfileGate) return _profilePersistent && IsReady;
        }
    }

    // V140: el perfil puede reemplazarse si el controlador que lo originó dejó de existir.
    // El propietario principal es el WebView2 persistente de ExtensionRuntime.
    public static void AttachProfile(CoreWebView2Profile profile, bool persistentOwner = false)
    {
        if (profile == null) return;
        try { if (profile.IsInPrivateModeEnabled) return; } catch { }
        lock (ProfileGate)
        {
            if (_profilePersistent && !persistentOwner) return;
            _profile = profile;
            _profilePersistent = persistentOwner;
        }
    }

    public static void InvalidateProfile()
    {
        lock (ProfileGate)
        {
            _profile = null;
            _profilePersistent = false;
        }
    }

    private static CoreWebView2Profile Profile
    {
        get
        {
            lock (ProfileGate)
            {
                if (_profile == null)
                    throw new InvalidOperationException("El perfil WebView2 aún no está inicializado.");
                try
                {
                    _ = _profile.ProfileName;
                    return _profile;
                }
                catch (Exception ex)
                {
                    _profile = null;
                    _profilePersistent = false;
                    throw new InvalidOperationException("El perfil de extensiones dejó de estar disponible. Vuelve a abrir Add-ons.", ex);
                }
            }
        }
    }
    public static async Task<IReadOnlyList<CoreWebView2BrowserExtension>> ListAsync() => await Profile.GetBrowserExtensionsAsync();
    public static Task<CoreWebView2BrowserExtension> InstallAsync(string sourceFolder) => InstallAsync(sourceFolder, null);
    public static async Task<CoreWebView2BrowserExtension> InstallAsync(string sourceFolder, string? catalogId)
    {
        await InstallGate.WaitAsync();
        try
        {
            var info = ExtensionValidator.Validate(sourceFolder);
            Directory.CreateDirectory(Paths.UserExtensions);
            string safe = string.Concat(info.Name.Select(c => char.IsLetterOrDigit(c) ? c : '_')).Trim('_');
            string catalogSafe = string.IsNullOrWhiteSpace(catalogId) ? "" : string.Concat(catalogId.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')).Trim('_');
            if (catalogId != null && catalogSafe.Length == 0) throw new InvalidDataException("Identificador de catálogo no válido.");
            string target = Path.Combine(Paths.UserExtensions, catalogSafe.Length == 0 ? safe + "_" + info.Version : catalogSafe + "_" + info.Version);
            string staging = target + ".installing-" + Guid.NewGuid().ToString("N");
            string backup = target + ".previous-" + Guid.NewGuid().ToString("N");
            bool hadPrevious = Directory.Exists(target);
            bool previousMoved = false;
            bool stagingPromoted = false;
            try
            {
                CopyTree(info.Folder, staging);
                if (hadPrevious)
                {
                    Directory.Move(target, backup);
                    previousMoved = true;
                }
                Directory.Move(staging, target);
                stagingPromoted = true;
                var added = await Profile.AddBrowserExtensionAsync(target);
                ExtensionRuntime.Remember(added.Id, target);
                if (Directory.Exists(backup)) Directory.Delete(backup, true);
                return added;
            }
            catch
            {
                try { Directory.Delete(staging, true); } catch { }
                try { if (stagingPromoted && Directory.Exists(target)) Directory.Delete(target, true); } catch { }
                try { if (previousMoved && Directory.Exists(backup) && !Directory.Exists(target)) Directory.Move(backup, target); } catch { }
                throw;
            }
        }
        finally
        {
            InstallGate.Release();
        }
    }
    public static string? FindInstalledFolder(CoreWebView2BrowserExtension ext)
    {
        // V135: 1) mapa ID -> carpeta  2) carpeta "chrome-<id>_<versión>"  3) nombre (resolviendo __MSG_x__).
        string? known = ExtensionRuntime.FolderFor(ext.Id);
        if (known != null) return known;
        try
        {
            var roots = new List<string>();
            if (Directory.Exists(Paths.UserExtensions)) roots.Add(Paths.UserExtensions);
            string managed = Path.Combine(AppContext.BaseDirectory, "ManagedExtensions");
            if (Directory.Exists(managed)) roots.Add(managed);
            foreach (string root in roots)
            foreach (string manifestPath in Directory.GetFiles(root, "manifest.json", SearchOption.AllDirectories))
            {
                try
                {
                    string dir = Path.GetDirectoryName(manifestPath)!;
                    string top = Path.GetRelativePath(root, dir).Split(Path.DirectorySeparatorChar)[0];
                    var info = ExtensionValidator.Validate(dir);
                    bool byId = top.StartsWith("chrome-" + ext.Id, StringComparison.OrdinalIgnoreCase);
                    string resolved = ExtensionRuntime.ResolveName(dir, info.Name);
                    bool byName = string.Equals(info.Name, ext.Name, StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(resolved, ext.Name, StringComparison.OrdinalIgnoreCase);
                    if (byId || byName) { ExtensionRuntime.Remember(ext.Id, info.Folder); return info.Folder; }
                }
                catch { }
            }
        }
        catch (Exception ex) { Program.Log(ex); }
        return null;
    }

    public static IReadOnlyList<string> FindUiPages(CoreWebView2BrowserExtension ext)
    {
        string? folder = FindInstalledFolder(ext); if (folder == null) return [];
        var pages = new List<string>();
        string rootFull = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string clean = value.Replace('\\', '/').TrimStart('/');
            if (clean.Contains("..", StringComparison.Ordinal)) return;
            string full = Path.GetFullPath(Path.Combine(folder, clean.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return;
            if (!pages.Contains(clean, StringComparer.OrdinalIgnoreCase) && File.Exists(full)) pages.Add(clean);
        }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            var r = doc.RootElement;
            // V135: el popup va primero; ahora se abre en una ventana visible y en el perfil correcto.
            if (r.TryGetProperty("action", out var action0) && action0.ValueKind == JsonValueKind.Object && action0.TryGetProperty("default_popup", out var popup0) && popup0.ValueKind == JsonValueKind.String) Add(popup0.GetString());
            if (r.TryGetProperty("browser_action", out var ba) && ba.ValueKind == JsonValueKind.Object && ba.TryGetProperty("default_popup", out var bap) && bap.ValueKind == JsonValueKind.String) Add(bap.GetString());
            if (r.TryGetProperty("options_ui", out var optionsUi) && optionsUi.ValueKind == JsonValueKind.Object && optionsUi.TryGetProperty("page", out var page) && page.ValueKind == JsonValueKind.String) Add(page.GetString());
            if (r.TryGetProperty("options_page", out var options) && options.ValueKind == JsonValueKind.String) Add(options.GetString());
            if (r.TryGetProperty("side_panel", out var side) && side.ValueKind == JsonValueKind.Object && side.TryGetProperty("default_path", out var sidePage) && sidePage.ValueKind == JsonValueKind.String) Add(sidePage.GetString());

            string[] terms = ["onboarding", "welcome", "login", "signin", "sign-in", "auth", "settings", "options"];
            foreach (string file in Directory.GetFiles(folder, "*.html", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(folder, file).Replace('\\', '/');
                if (terms.Any(t => rel.Contains(t, StringComparison.OrdinalIgnoreCase))) Add(rel);
            }
            if (r.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.Object && action.TryGetProperty("default_popup", out var popup) && popup.ValueKind == JsonValueKind.String) Add(popup.GetString());
        }
        catch (Exception ex) { Program.Log(ex); }
        return pages;
    }

    public static async Task<CoreWebView2BrowserExtension?> FindProtonAsync()
    {
        var all = await ListAsync();
        return all.FirstOrDefault(x => x.Name.Contains("Proton VPN", StringComparison.OrdinalIgnoreCase) || x.Id == "jplgfhpmjnbigmhklmmbgecoobifkmpa");
    }

    public static async Task<CoreWebView2BrowserExtension?> EnsureProtonAsync()
    {
        var registered = await FindProtonAsync();
        if (registered != null) return registered;
        string folder = Path.Combine(AppContext.BaseDirectory, "ManagedExtensions", "ProtonVPN");
        if (!File.Exists(Path.Combine(folder, "manifest.json"))) return null;
        var manifest = ExtensionValidator.Validate(folder);
        var all = await ListAsync();
        var existing = all.FirstOrDefault(x => string.Equals(x.Name, manifest.Name, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;
        var added = await Profile.AddBrowserExtensionAsync(folder);
        ExtensionRuntime.Remember(added.Id, folder);
        return added;
    }
    private static void CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(source, file);
            if (rel.StartsWith("..")) throw new InvalidDataException("Ruta insegura en la extensión.");
            string dst = Path.Combine(target, rel); Directory.CreateDirectory(Path.GetDirectoryName(dst)!); File.Copy(file, dst, true);
        }
    }
}
