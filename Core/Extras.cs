// Zhaitos Browser - Extras de la versión 33.
// Zoom recordado por sitio, pestañas cerradas, sesión, permisos de sitios, certificados no válidos,
// recorte del Referer y exportación/importación cifrada de la bóveda.
// Todo es por eventos: no hay temporizadores ni sondeos, así que no consume nada mientras no se usa.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal sealed class VaultEntry
{
    public string u { get; set; } = "";
    public string n { get; set; } = "";
    public string p { get; set; } = "";
}

internal sealed class ExportFile
{
    public int v { get; set; }
    public string kdf { get; set; } = "";
    public int iter { get; set; }
    public string salt { get; set; } = "";
    public string nonce { get; set; } = "";
    public string tag { get; set; } = "";
    public string data { get; set; } = "";
}

internal sealed record PermEvent(DateTime Time, string Site, string What, string Result);

internal static class Extras
{
    // ───────────── Zoom por sitio ─────────────

    private static Dictionary<string, double>? _zoom;
    private static Dictionary<string, double> ZoomMap => _zoom ??= Store.Load<Dictionary<string, double>>("zoom.json");

    public static double GetZoom(string host) =>
        ZoomMap.TryGetValue(host.ToLowerInvariant(), out var z) ? Math.Clamp(z, 0.25, 5.0) : 1.0;

    /// <summary>Guarda el zoom de un sitio. Devuelve true solo si cambió algo.</summary>
    public static bool SetZoom(string host, double z)
    {
        host = host.ToLowerInvariant();
        z = Math.Round(Math.Clamp(z, 0.25, 5.0), 2);
        if (Math.Abs(GetZoom(host) - z) < 0.005) return false;

        if (Math.Abs(z - 1.0) < 0.005) ZoomMap.Remove(host);
        else ZoomMap[host] = z;

        if (ZoomMap.Count > 500)
            foreach (var k in ZoomMap.Keys.Take(100).ToList()) ZoomMap.Remove(k);

        Store.Save("zoom.json", ZoomMap);
        return true;
    }

    // ───────────── Pestañas cerradas y sesión ─────────────

    private static readonly List<Item> Closed = new();

    public static bool IsRestorable(string? url) =>
        !string.IsNullOrEmpty(url) &&
        url.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
        !StartPage.IsStartPage(url) &&
        !LibHost.IsLibraryUrl(url);

    public static void RememberClosed(string? url, string title)
    {
        if (!IsRestorable(url)) return;
        Closed.Add(new Item { Title = title, Url = url! });
        if (Closed.Count > 20) Closed.RemoveAt(0);
    }

    public static Item? PopClosed()
    {
        if (Closed.Count == 0) return null;
        var it = Closed[^1];
        Closed.RemoveAt(Closed.Count - 1);
        return it;
    }

    public static List<Item> LoadSession() => ThroughRust(Store.Load<List<Item>>("session.json"));

    public static void SaveSession(List<Item> items) => Store.Save("session.json", ThroughRust(items));

    private sealed record SnapTab(ulong id, string url, string title);
    private sealed record Snapshot(int version, ulong? active, List<SnapTab> tabs);

    /// <summary>Fase 11: en modo "on" la sesion pasa por el estado de pestañas de Rust (RustSession, Fase 2):
    /// maximo 500 pestañas, URL de hasta 8192 bytes sin caracteres de control, titulo de hasta 1024 bytes.
    /// Las entradas que no cumplen se descartan en vez de restaurarse.</summary>
    private static List<Item> ThroughRust(List<Item> items)
    {
        if (!RustCore.Active || items.Count == 0) return items;
        try
        {
            using var s = new RustSession();
            int dropped = 0;
            foreach (var it in items)
            {
                if (!IsRestorable(it.Url)) { dropped++; continue; }
                try { s.OpenTab(it.Url, it.Title ?? ""); }
                catch (RustCoreException) { dropped++; }
            }
            var snap = System.Text.Json.JsonSerializer.Deserialize<Snapshot>(s.ExportJson());
            if (snap == null) return items;
            if (dropped > 0) Program.Log(new InvalidOperationException($"Sesión: {dropped} pestaña(s) descartada(s) por no ser válidas."));
            return snap.tabs.Select(t => new Item { Url = t.url, Title = t.title }).ToList();
        }
        catch (Exception ex)
        {
            RustCore.ReportMismatch("session-error", ex.Message);
            return items;
        }
    }

    // ───────────── Limpieza al cerrar ─────────────

    public static string PendingFile => Path.Combine(Paths.Data, "limpieza.pendiente");

    public static bool StartupChecked;

    /// <summary>Marca que hay una limpieza por hacer. Si el navegador se cierra mal, se hace al volver a abrir.</summary>
    public static void SetPending(bool on)
    {
        try
        {
            if (on)
            {
                Directory.CreateDirectory(Paths.Data);
                File.WriteAllText(PendingFile, DateTime.Now.ToString("o"));
            }
            else if (File.Exists(PendingFile))
            {
                File.Delete(PendingFile);
            }
        }
        catch
        {
        }
    }

    // ───────────── Permisos de sitios ─────────────

    public static readonly List<PermEvent> PermLog = new();

    private static string PermKey(string host, string kind) => host.ToLowerInvariant() + "|" + kind;

    public static bool IsPermBlocked(string host, string kind) =>
        Shared.Settings.PermissionBlocked.Contains(PermKey(host, kind));

    public static void BlockPerm(string host, string kind)
    {
        string key = PermKey(host, kind);
        if (Shared.Settings.PermissionBlocked.Contains(key)) return;
        Shared.Settings.PermissionBlocked.Add(key);
        Store.Save("settings.json", Shared.Settings);
    }

    public static void LogPerm(string site, string what, string result)
    {
        PermLog.Insert(0, new PermEvent(DateTime.Now, site, what, result));
        if (PermLog.Count > 100) PermLog.RemoveRange(100, PermLog.Count - 100);
    }

    // ───────────── Certificados no válidos ─────────────

    private static readonly HashSet<string> CertAllowedHosts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, DateTime> CertPrompted = new(StringComparer.OrdinalIgnoreCase);

    public static bool CertAllowed(string host) => CertAllowedHosts.Contains(host);

    public static void AllowCert(string host) => CertAllowedHosts.Add(host);

    public static void ResetCerts() => CertAllowedHosts.Clear();

    /// <summary>Evita preguntar varias veces seguidas por el mismo sitio.</summary>
    public static bool ShouldPromptCert(string host)
    {
        if (CertPrompted.TryGetValue(host, out var t) && DateTime.UtcNow - t < TimeSpan.FromSeconds(8)) return false;
        CertPrompted[host] = DateTime.UtcNow;
        return true;
    }

    public static bool IsCertError(CoreWebView2WebErrorStatus s) =>
        s == CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect ||
        s == CoreWebView2WebErrorStatus.CertificateExpired ||
        s == CoreWebView2WebErrorStatus.ClientCertificateContainsErrors ||
        s == CoreWebView2WebErrorStatus.CertificateRevoked ||
        s == CoreWebView2WebErrorStatus.CertificateIsInvalid;

    public static string CertReason(CoreWebView2WebErrorStatus s) => s switch
    {
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect => "el nombre del certificado no coincide con el sitio",
        CoreWebView2WebErrorStatus.CertificateExpired => "el certificado está vencido",
        CoreWebView2WebErrorStatus.CertificateRevoked => "el certificado fue revocado",
        CoreWebView2WebErrorStatus.ClientCertificateContainsErrors => "el certificado tiene errores",
        _ => "el certificado no es válido o no es de confianza"
    };

    // ───────────── Referer mínimo entre sitios ─────────────

    /// <summary>Entre sitios distintos, el Referer solo lleva el origen (sin ruta ni parámetros).</summary>
    public static void TrimReferer(CoreWebView2HttpRequestHeaders headers, Uri target)
    {
        try
        {
            if (!headers.Contains("Referer")) return;
            if (!Uri.TryCreate(headers.GetHeader("Referer"), UriKind.Absolute, out var from)) return;
            if (from.PathAndQuery.Length <= 1) return;
            if (Shield.SameSite(from.Host, target.Host)) return;
            headers.SetHeader("Referer", from.GetLeftPart(UriPartial.Authority) + "/");
        }
        catch
        {
        }
    }

    // ───────────── Utilidades ─────────────

    public static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (char ch in name ?? "")
            if (Array.IndexOf(bad, ch) < 0) sb.Append(ch);
        string s = sb.ToString().Trim().TrimEnd('.');
        if (s.Length > 80) s = s[..80].TrimEnd();
        return s.Length == 0 ? "pagina" : s;
    }

    // ───────────── Exportar / importar la bóveda ─────────────

    private const int ExportIter = 600_000;
    private static readonly byte[] ExportAad = Encoding.UTF8.GetBytes("ZhaidBrowser.VaultExport.v1");

    /// <summary>AES-256-GCM con clave derivada de la contraseña de exportación (PBKDF2-SHA256, 600 000 vueltas).</summary>
    public static byte[] SealExport(List<VaultEntry> entries, string password)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(entries);
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, ExportIter, HashAlgorithmName.SHA256, 32);
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[16];
        try
        {
            using var gcm = new AesGcm(key, 16);
            gcm.Encrypt(nonce, plain, cipher, tag, ExportAad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }

        var file = new ExportFile
        {
            v = 1, kdf = "PBKDF2-SHA256", iter = ExportIter,
            salt = Convert.ToBase64String(salt), nonce = Convert.ToBase64String(nonce),
            tag = Convert.ToBase64String(tag), data = Convert.ToBase64String(cipher)
        };
        return JsonSerializer.SerializeToUtf8Bytes(file, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Lanza CryptographicException si el archivo no es válido o la contraseña no es correcta.</summary>
    public static List<VaultEntry> OpenExport(byte[] fileBytes, string password)
    {
        ExportFile? f;
        try { f = JsonSerializer.Deserialize<ExportFile>(fileBytes); }
        catch (JsonException) { throw new CryptographicException("Archivo no válido."); }

        if (f == null || f.v != 1 || f.iter < 100_000 || f.iter > 5_000_000)
            throw new CryptographicException("Archivo no válido.");

        byte[] salt, nonce, tag, cipher;
        try
        {
            salt = Convert.FromBase64String(f.salt);
            nonce = Convert.FromBase64String(f.nonce);
            tag = Convert.FromBase64String(f.tag);
            cipher = Convert.FromBase64String(f.data);
        }
        catch (FormatException)
        {
            throw new CryptographicException("Archivo no válido.");
        }

        if (salt.Length < 8 || nonce.Length != 12 || tag.Length != 16 || cipher.Length == 0 ||
            cipher.Length > 16 * 1024 * 1024)
            throw new CryptographicException("Archivo no válido.");

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, f.iter, HashAlgorithmName.SHA256, 32);
        byte[] plain = new byte[cipher.Length];
        try
        {
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(nonce, cipher, tag, plain, ExportAad);

            List<VaultEntry>? list;
            try { list = JsonSerializer.Deserialize<List<VaultEntry>>(plain); }
            catch (JsonException) { throw new CryptographicException("Archivo no válido."); }

            return (list ?? new List<VaultEntry>())
                .Where(x => !string.IsNullOrEmpty(x.u) && x.u.Length <= 2048 &&
                            x.n != null && x.n.Length <= 512 &&
                            !string.IsNullOrEmpty(x.p) && x.p.Length <= 4096)
                .Take(10_000)
                .ToList();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Pide una contraseña en un cuadro oscuro. Devuelve null si se cancela.</summary>
    public static string? PromptPassword(IWin32Window owner, string title, string message, bool confirm)
    {
        using var f = Ui.DarkForm(title, Ui.S(580), Ui.S(confirm ? 370 : 300));
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false;

        var msg = new Label
        {
            Text = message, Dock = DockStyle.Top, Height = Ui.S(104),
            Padding = new Padding(Ui.S(18), Ui.S(14), Ui.S(18), 0), ForeColor = Ui.Fg, Font = Ui.Mono(10)
        };
        var t1 = new TextBox { UseSystemPasswordChar = true, Font = Ui.Mono(10) };
        var t2 = new TextBox { UseSystemPasswordChar = true, Font = Ui.Mono(10) };
        var err = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(26), Padding = new Padding(Ui.S(18), Ui.S(4), 0, 0),
            ForeColor = Ui.Bad, Font = Ui.Mono(9)
        };

        Panel Field(string label, TextBox t)
        {
            var p = new Panel
            {
                Dock = DockStyle.Top, Height = Ui.S(60), BackColor = Ui.Bg,
                Padding = new Padding(Ui.S(18), Ui.S(2), Ui.S(18), Ui.S(6))
            };
            var l = new Label { Text = label, Dock = DockStyle.Top, Height = Ui.S(22), ForeColor = Ui.Dim, Font = Ui.Mono(9) };
            p.Controls.Add(Ui.InputBox(t));
            p.Controls.Add(l);
            return p;
        }

        string? result = null;
        var row = Ui.ButtonRow(rightToLeft: true);
        var ok = Ui.DialogButton("Aceptar", () =>
        {
            if (confirm && t1.Text.Length < 8) { err.Text = "Usa al menos 8 caracteres."; return; }
            if (!confirm && t1.Text.Length == 0) return;
            if (confirm && t1.Text != t2.Text) { err.Text = "Las contraseñas no coinciden."; return; }
            result = t1.Text;
            f.Close();
        }, primary: true);
        var cancel = Ui.DialogButton("Cancelar", () => f.Close());
        row.Controls.Add(ok);
        row.Controls.Add(cancel);
        f.AcceptButton = ok;
        f.CancelButton = cancel;

        f.Controls.Add(err);
        if (confirm) f.Controls.Add(Field("Repite la contraseña", t2));
        f.Controls.Add(Field("Contraseña", t1));
        f.Controls.Add(msg);
        f.Controls.Add(Ui.DialogHeader(title));
        f.Controls.Add(row);

        f.Shown += (s, e) => t1.Focus();
        f.ShowDialog(owner);
        return result;
    }
}
