using Microsoft.Web.WebView2.Core;
using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;

namespace ZhaidBrowser;

internal sealed class AddonCatalog
{
    public int Schema { get; set; } = 1;
    public DateTime GeneratedAt { get; set; }
    public List<AddonEntry> Extensions { get; set; } = new();
}

internal sealed class AddonEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Version { get; set; } = "";
    public int ManifestVersion { get; set; } = 3;
    public string Category { get; set; } = "other";
    public string Description { get; set; } = "";
    public string PackageUrl { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string MinimumZhaitosVersion { get; set; } = "127.0.0";
    public bool Verified { get; set; }
    public string Compatibility { get; set; } = "experimental";
    public List<string> Permissions { get; set; } = new();
    public List<string> HostPermissions { get; set; } = new();
    public string Homepage { get; set; } = "";
    public string Source { get; set; } = "";
    public string License { get; set; } = "";
}

internal static class AddonCatalogService
{
    private const long MaxDownload = 50L * 1024 * 1024;
    private const long MaxExpanded = 150L * 1024 * 1024;
    private const int MaxFiles = 10000;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static string LocalCatalog => Path.Combine(AppContext.BaseDirectory, "Addons", "catalog-v1.json");

    public static async Task<(AddonCatalog Catalog, string Source)> LoadAsync()
    {
        // V130: catálogo autocontenido. El instalador despliega Addons\catalog-v1.json;
        // el usuario no necesita descargar ni publicar un archivo adicional para usar Zhaitos Add-ons.
        if (!File.Exists(LocalCatalog))
            return (new AddonCatalog(), "Catálogo integrado no encontrado");
        try
        {
            return (Parse(await File.ReadAllTextAsync(LocalCatalog)), "Catálogo integrado V130");
        }
        catch (Exception ex)
        {
            Program.Log(new IOException("No se pudo leer el catálogo integrado de Zhaitos Add-ons.", ex));
            return (new AddonCatalog(), "Catálogo integrado dañado");
        }
    }

    private static AddonCatalog Parse(string json)
    {
        var c = JsonSerializer.Deserialize<AddonCatalog>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("El catálogo de extensiones está vacío.");
        if (c.Schema != 1) throw new InvalidDataException("Versión de catálogo no compatible.");
        c.Extensions = c.Extensions.Where(ValidEntry).GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        return c;
    }

    private static bool ValidEntry(AddonEntry x) =>
        !string.IsNullOrWhiteSpace(x.Id) && !string.IsNullOrWhiteSpace(x.Name) &&
        !string.IsNullOrWhiteSpace(x.Version) && x.ManifestVersion == 3;

    public static async Task<CoreWebView2BrowserExtension> InstallAsync(AddonEntry addon, IProgress<int>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(addon.PackageUrl) || string.IsNullOrWhiteSpace(addon.Sha256))
            throw new InvalidOperationException("Esta ficha todavía no tiene un paquete publicable.");
        if (!Uri.TryCreate(addon.PackageUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new SecurityException("La dirección del paquete no es HTTPS.");
        if (addon.Size is <= 0 or > MaxDownload) throw new InvalidDataException("Tamaño de paquete no permitido.");

        string temp = Path.Combine(Path.GetTempPath(), "ZhaitosAddon-" + Guid.NewGuid().ToString("N"));
        string zip = Path.Combine(temp, "package.zip");
        string unpacked = Path.Combine(temp, "unpacked");
        Directory.CreateDirectory(temp);
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            long? remoteSize = response.Content.Headers.ContentLength;
            if (remoteSize is > MaxDownload) throw new InvalidDataException("El paquete supera 50 MB.");
            await using (var input = await response.Content.ReadAsStreamAsync())
            await using (var output = File.Create(zip))
            {
                byte[] buffer = new byte[81920]; long total = 0; int read;
                while ((read = await input.ReadAsync(buffer)) > 0)
                {
                    total += read; if (total > MaxDownload) throw new InvalidDataException("El paquete supera 50 MB.");
                    await output.WriteAsync(buffer.AsMemory(0, read));
                    if (remoteSize > 0) progress?.Report((int)Math.Clamp(total * 65 / remoteSize.Value, 0, 65));
                }
            }

            string actual;
            await using (var hashStream = File.OpenRead(zip)) actual = Convert.ToHexString(await SHA256.HashDataAsync(hashStream)).ToLowerInvariant();
            string expected = addon.Sha256.Replace(" ", "").ToLowerInvariant();
            if (expected.Length != 64 || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actual), Convert.FromHexString(expected)))
                throw new SecurityException("El SHA-256 del paquete no coincide con el catálogo.");
            progress?.Report(70);

            ExtractSafe(zip, unpacked);
            string root = FindManifestRoot(unpacked);
            var manifest = ExtensionValidator.Validate(root);
            if (!string.Equals(manifest.Version, addon.Version, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("La versión del paquete no coincide con el catálogo.");
            progress?.Report(85);
            var installed = await ExtensionManager.InstallAsync(root, addon.Id);
            progress?.Report(100);
            SaveReceipt(addon, installed.Id);
            return installed;
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    private static void ExtractSafe(string zipPath, string destination)
    {
        Directory.CreateDirectory(destination);
        string root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        long expanded = 0; int files = 0;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (++files > MaxFiles) throw new InvalidDataException("El paquete contiene demasiados archivos.");
            expanded += entry.Length; if (expanded > MaxExpanded) throw new InvalidDataException("El paquete extraído supera 150 MB.");
            string target = Path.GetFullPath(Path.Combine(destination, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new SecurityException("El paquete contiene una ruta insegura.");
            if (string.IsNullOrEmpty(entry.Name)) { Directory.CreateDirectory(target); continue; }
            string ext = Path.GetExtension(target).ToLowerInvariant();
            if (ext is ".exe" or ".msi" or ".cmd" or ".bat" or ".ps1" or ".dll") throw new SecurityException("El paquete contiene ejecutables no permitidos.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, true);
        }
    }

    private static string FindManifestRoot(string folder)
    {
        if (File.Exists(Path.Combine(folder, "manifest.json"))) return folder;
        var hits = Directory.GetFiles(folder, "manifest.json", SearchOption.AllDirectories);
        if (hits.Length != 1) throw new InvalidDataException("El paquete debe contener un único manifest.json.");
        return Path.GetDirectoryName(hits[0])!;
    }

    private static void SaveReceipt(AddonEntry x, string browserId)
    {
        Directory.CreateDirectory(Paths.UserExtensions);
        string file = Path.Combine(Paths.UserExtensions, "installed-catalog.json");
        Dictionary<string, object> map;
        try { map = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(file)) ?? new() : new(); }
        catch { map = new(); }
        map[x.Id] = new { x.Name, x.Version, BrowserId = browserId, InstalledAt = DateTime.UtcNow };
        string json = JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true });
        string temp = file + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, file, true);
    }
}
