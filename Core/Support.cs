// Zhaitos Browser - Rutas, ajustes, almacenamiento y estado compartido
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZhaidBrowser.Security.Vault;

namespace ZhaidBrowser;

internal static class Paths
{
    public static string Data => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZhaidBrowser");

    public static string WebData => Path.Combine(Data, "WebData");
    public static string UserExtensions => Path.Combine(Data, "UserExtensions");
}

internal sealed class Item
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
}

/// <summary>Regla definida por el usuario para detectar título y número de episodio/capítulo en una página abierta.</summary>
internal sealed class SiteRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Kind { get; set; } = "anime";
    public string TitleSel { get; set; } = "";
    public string NumberSel { get; set; } = "";
    public string NumberRegex { get; set; } = "";
    public bool Auto { get; set; }
    public bool Enabled { get; set; } = true;
}

internal sealed class AppSettings
{
    public string? ManualProfile { get; set; }
    public string Home { get; set; } = "https://zhaid.home/index.html";
    public string SearchEngine { get; set; } = "https://duckduckgo.com/?q=";
    public bool SaveHistory { get; set; } = true;
    public bool HttpsOnly { get; set; } = true;
    /// <summary>Escudo de descargas. strict bloquea descargas automáticas/no iniciadas por el usuario y ejecutables; ask pregunta; off permite.</summary>
    public string DownloadShield { get; set; } = "strict";
    /// <summary>V78 · Minutos de inactividad antes de dormir una pestaña (0 = según el perfil de rendimiento).</summary>
    public int SleepAfterMinutes { get; set; } = 0;
    /// <summary>V79 · Analizar lo descargado con el antivirus de Windows al terminar la descarga.</summary>
    public bool ScanDownloads { get; set; } = true;
    /// <summary>V79 · Dirección https del archivo zhaid-update.json (vacía = actualizaciones desactivadas).</summary>
    public string UpdateUrl { get; set; } = "https://github.com/Sr343/Zhaitos-Browser/releases/latest/download/zhaid-update.json";
    public bool AutoUpdateCheck { get; set; } = true;
    public long LastUpdateCheckUtc { get; set; }
    public string SkippedVersion { get; set; } = "";
    /// <summary>V78 · Minutos dormida antes de liberar su memoria por completo (0 = nunca).</summary>
    public int DiscardAfterMinutes { get; set; } = 30;
    /// <summary>V78 · Sitios que nunca se duermen (música, streams, chats).</summary>
    public List<string> NoSleepSites { get; set; } = new();
    public List<string> DownloadAllowedSites { get; set; } = new();

    public List<string> PopupAllowedSites { get; set; } = new();
    public bool FingerprintProtection { get; set; } = true;
    public bool YouTubeAds { get; set; } = true;
    public bool ListEngine { get; set; } = true;
    public List<string> ShieldOff { get; set; } = new();
    public List<string> FingerprintOff { get; set; } = new();
    public List<SiteRule> ProviderRules { get; set; } = new();
    public string DnsMode { get; set; } = "auto";
    public string TunnelMode { get; set; } = "off";
    public string TunnelHost { get; set; } = "";
    public int TunnelPort { get; set; } = 1080;
    public int TunnelSshPort { get; set; } = 22;
    public string TunnelUser { get; set; } = "zhaid";
    public int TunnelLocalPort { get; set; } = 10808;
    public List<string> TunnelSites { get; set; } = new(Net.DefaultTunnelSites);
    /// <summary>V87 · Interfaz del navegador: "zhaitos" (paneles laterales) o "classic" (pestañas arriba).</summary>
    public string UiMode { get; set; } = "zhaitos";
    public bool ShowLeft { get; set; } = true;
    public bool ShowRight { get; set; } = true;
    public bool ShowFooter { get; set; } = true;
    public bool ClearOnExit { get; set; }
    public bool RestoreSession { get; set; }
    public bool TrimReferer { get; set; } = true;
    public List<string> PermissionBlocked { get; set; } = new();
    /// <summary>Sitios donde la prevención de rastreo pasa de estricta a equilibrada para que funcionen (p. ej. Twitch).</summary>
    public List<string> CompatSites { get; set; } = new();
}

/// <summary>
/// Favoritos, historial y ajustes se guardan cifrados con DPAPI (cuenta actual de Windows).
/// Los archivos antiguos en texto plano se leen y se vuelven a guardar cifrados.
/// </summary>
internal static class Store
{
    private const string Magic = "ZBDPAPI1:";
    private static readonly byte[] Entropy = SHA256.HashData(Encoding.UTF8.GetBytes("ZhaidBrowser.Store.v1"));

    public static T Load<T>(string file) where T : new()
    {
        string path = Path.Combine(Paths.Data, file);
        try
        {
            if (!File.Exists(path)) return new T();
            string text = File.ReadAllText(path);
            string json;
            if (text.StartsWith(Magic, StringComparison.Ordinal))
            {
                byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(text[Magic.Length..]), Entropy,
                    DataProtectionScope.CurrentUser);
                try { json = Encoding.UTF8.GetString(plain); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            else
            {
                json = text;
            }

            var value = JsonSerializer.Deserialize<T>(json) ?? new T();
            if (!text.StartsWith(Magic, StringComparison.Ordinal)) Save(file, value);
            return value;
        }
        catch (Exception ex)
        {
            Program.Log(new IOException("No se pudo leer " + file, ex));
            try
            {
                string bak = path + ".bak";
                if (File.Exists(bak))
                {
                    File.Copy(bak, path, true);
                    return Load<T>(file);
                }
                File.Move(path, path + ".ilegible-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
            }
            catch (Exception recoveryEx) { Program.Log(recoveryEx); }
            return new T();
        }
    }

    public static void Save<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(Paths.Data);
            string path = Path.Combine(Paths.Data, file);
            string tmp = path + ".tmp";
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(value);
            string text;
            try
            {
                byte[] sealedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
                text = Magic + Convert.ToBase64String(sealedBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
            // Fase 6: en modo "on", Rust escribe de forma duradera (sync al disco + .bak + reemplazo atomico).
            if (RustData.TryWrite(path, Encoding.UTF8.GetBytes(text))) return;
            File.WriteAllText(tmp, text);
            string bak = path + ".bak";
            if (File.Exists(path)) File.Copy(path, bak, true);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Program.Log(new IOException("No se pudo guardar " + file, ex));
        }
    }
}

internal static class Shared
{
    public static readonly List<BrowserForm> Windows = new();
    public static readonly AppSettings Settings = LoadSettings();

    /// <summary>Fase 6: los ajustes se validan en Rust al arrancar (ver RustData.Sanitize).</summary>
    private static AppSettings LoadSettings()
    {
        var s = Store.Load<AppSettings>("settings.json");
        var clean = RustData.Sanitize(s, out int fixes);
        if (fixes > 0 && !ReferenceEquals(clean, s)) Store.Save("settings.json", clean);
        return clean;
    }
    public static readonly List<Item> Favorites = Store.Load<List<Item>>("favorites.json");
    public static readonly List<Item> History = Store.Load<List<Item>>("history.json");
    public static readonly AdaptiveEngine Engine = new();
    public static readonly PasswordVault Vault = new(verifier: new WindowsPasswordVerifier
    {
        OwnerProvider = () => Form.ActiveForm?.Handle ?? IntPtr.Zero
    });
    public static readonly HashSet<string> HttpAllowed = new(StringComparer.OrdinalIgnoreCase);
    public static int Blocked;
    public static int PopupsBlocked;
    public static int YtAds;
}

internal sealed class CredMsg
{
    public string kind { get; set; } = "";
    public string user { get; set; } = "";
    public string pass { get; set; } = "";
    public string action { get; set; } = "";
}
