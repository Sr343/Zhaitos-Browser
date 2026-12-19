// Zhaid Browser - Importación desde otros navegadores (Chrome, Edge, Brave, Opera, Vivaldi, Firefox, LibreWolf...)
// Solo lee: copia los archivos a una carpeta temporal, los lee y borra la copia sobrescribiéndola.
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace ZhaidBrowser;

internal enum SourceKind { Chromium, Firefox }

internal sealed record BrowserSource(string Browser, string Profile, string Dir, SourceKind Kind, string? LocalState)
{
    public override string ToString() => $"{Browser}  ·  {Profile}";
}

internal sealed class ImportedLogin
{
    public string Url { get; set; } = "";
    public string User { get; set; } = "";
    public char[] Password { get; set; } = Array.Empty<char>();
}

internal sealed class ImportResult
{
    public List<Item> Bookmarks { get; } = new();
    public List<Item> History { get; } = new();
    public List<ImportedLogin> Logins { get; } = new();
    public int AppBound { get; set; }
    public int Undecryptable { get; set; }
    public List<string> Warnings { get; } = new();

    public void ClearSecrets()
    {
        foreach (var l in Logins) Array.Clear(l.Password);
    }
}

internal static class BrowserImporter
{
    private const int MaxHistory = 1000;

    // ───────────── Detección ─────────────

    public static List<BrowserSource> Detect()
    {
        var list = new List<BrowserSource>();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var chromium = new (string Name, string Dir)[]
        {
            ("Google Chrome", Path.Combine(local, "Google", "Chrome", "User Data")),
            ("Microsoft Edge", Path.Combine(local, "Microsoft", "Edge", "User Data")),
            ("Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data")),
            ("Vivaldi", Path.Combine(local, "Vivaldi", "User Data")),
            ("Chromium", Path.Combine(local, "Chromium", "User Data")),
            ("Yandex", Path.Combine(local, "Yandex", "YandexBrowser", "User Data"))
        };

        foreach (var (name, dir) in chromium)
        {
            if (!Directory.Exists(dir)) continue;
            string localState = Path.Combine(dir, "Local State");
            foreach (var sub in SafeDirs(dir))
            {
                string folder = Path.GetFileName(sub);
                if (folder != "Default" && !folder.StartsWith("Profile ", StringComparison.Ordinal)) continue;
                if (!HasChromiumData(sub)) continue;
                list.Add(new BrowserSource(name, ProfileName(localState, folder), sub, SourceKind.Chromium, localState));
            }
        }

        foreach (var (name, dir) in new[]
                 {
                     ("Opera", Path.Combine(roam, "Opera Software", "Opera Stable")),
                     ("Opera GX", Path.Combine(roam, "Opera Software", "Opera GX Stable"))
                 })
        {
            if (!Directory.Exists(dir)) continue;
            string localState = Path.Combine(dir, "Local State");
            if (HasChromiumData(dir)) list.Add(new BrowserSource(name, "Principal", dir, SourceKind.Chromium, localState));
            string def = Path.Combine(dir, "Default");
            if (HasChromiumData(def)) list.Add(new BrowserSource(name, "Default", def, SourceKind.Chromium, localState));
        }

        foreach (var (name, dir) in new[]
                 {
                     ("Firefox", Path.Combine(roam, "Mozilla", "Firefox", "Profiles")),
                     ("LibreWolf", Path.Combine(roam, "librewolf", "Profiles")),
                     ("Waterfox", Path.Combine(roam, "Waterfox", "Profiles")),
                     ("Floorp", Path.Combine(roam, "Floorp", "Profiles")),
                     ("Zen", Path.Combine(roam, "zen", "Profiles"))
                 })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var sub in SafeDirs(dir))
            {
                if (!File.Exists(Path.Combine(sub, "places.sqlite"))) continue;
                string folder = Path.GetFileName(sub);
                int dot = folder.IndexOf('.');
                list.Add(new BrowserSource(name, dot >= 0 ? folder[(dot + 1)..] : folder, sub, SourceKind.Firefox, null));
            }
        }

        return list;
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch { return Array.Empty<string>(); }
    }

    private static bool HasChromiumData(string dir) =>
        File.Exists(Path.Combine(dir, "Bookmarks")) || File.Exists(Path.Combine(dir, "History")) ||
        File.Exists(Path.Combine(dir, "Login Data"));

    private static string ProfileName(string localState, string folder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(localState));
            if (doc.RootElement.GetProperty("profile").GetProperty("info_cache").TryGetProperty(folder, out var p) &&
                p.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()))
                return n.GetString()!;
        }
        catch
        {
        }
        return folder;
    }

    // ───────────── Importación ─────────────

    public static ImportResult Import(BrowserSource src, bool bookmarks, bool history, bool passwords)
    {
        var res = new ImportResult();
        string tmp = Path.Combine(Path.GetTempPath(), "ZhaidImport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);

        try
        {
            if (src.Kind == SourceKind.Chromium)
            {
                if (bookmarks) Try(res, src, "los favoritos", () => ChromiumBookmarks(src, res));
                if (history) Try(res, src, "el historial", () => ChromiumHistory(src, res, tmp));
                if (passwords) Try(res, src, "las contraseñas", () => ChromiumPasswords(src, res, tmp));
            }
            else
            {
                if (bookmarks || history) Try(res, src, "favoritos e historial", () => FirefoxPlaces(src, res, tmp, bookmarks, history));
                if (passwords)
                    res.Warnings.Add($"{src.Browser} cifra sus contraseñas con su propio sistema (NSS) y no se pueden leer " +
                                     "directamente. En " + src.Browser + " abre about:logins → menú ··· → «Exportar contraseñas» " +
                                     "y luego usa IMPORTAR → «Contraseñas desde CSV».");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            SecureDeleteFolder(tmp);
        }

        return res;
    }

    private static void Try(ImportResult res, BrowserSource src, string what, Action action)
    {
        try
        {
            action();
        }
        catch (IOException)
        {
            res.Warnings.Add($"No se pudo leer {what}: {src.Browser} los tiene bloqueados. Cierra {src.Browser} por completo y vuelve a intentarlo.");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            res.Warnings.Add($"No se pudo leer {what} de {src.Browser}: {ex.Message}");
        }
    }

    private static void ChromiumBookmarks(BrowserSource src, ImportResult res)
    {
        string file = Path.Combine(src.Dir, "Bookmarks");
        if (!File.Exists(file)) return;

        string text = ReadShared(file);
        if (RustImport.Bookmarks(0, text) is { } fromRust)
        {
            if (RustCore.Active) { res.Bookmarks.AddRange(fromRust); return; }
            var managed = new List<Item>();
            WalkAll(text, managed);
            if (!managed.Select(x => x.Url).SequenceEqual(fromRust.Select(x => x.Url)))
                RustCore.ReportMismatch("import-bookmarks", $"csharp={managed.Count} rust={fromRust.Count}");
            res.Bookmarks.AddRange(managed);
            return;
        }
        WalkAll(text, res.Bookmarks);
    }

    private static void WalkAll(string text, List<Item> output)
    {
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("roots", out var roots)) return;
        foreach (var root in roots.EnumerateObject()) Walk(root.Value, output);
    }

    private static void Walk(JsonElement node, List<Item> output)
    {
        if (node.ValueKind != JsonValueKind.Object) return;

        if (node.TryGetProperty("type", out var t) && t.GetString() == "url" && node.TryGetProperty("url", out var u))
        {
            string url = u.GetString() ?? "";
            if (IsWeb(url))
            {
                string title = node.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                output.Add(new Item { Title = string.IsNullOrWhiteSpace(title) ? url : title, Url = url });
            }
        }

        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var c in children.EnumerateArray()) Walk(c, output);
    }

    private static void ChromiumHistory(BrowserSource src, ImportResult res, string tmp)
    {
        string file = Path.Combine(src.Dir, "History");
        if (!File.Exists(file)) return;

        string copy = CopyDb(file, tmp);
        Query(copy, $"SELECT url, title, last_visit_time FROM urls WHERE hidden = 0 ORDER BY last_visit_time DESC LIMIT {MaxHistory}", r =>
        {
            string url = r.GetString(0);
            if (!IsWeb(url)) return;
            long t = r.IsDBNull(2) ? 0 : r.GetInt64(2);
            res.History.Add(new Item
            {
                Url = url,
                Title = r.IsDBNull(1) || string.IsNullOrWhiteSpace(r.GetString(1)) ? url : r.GetString(1),
                Time = t > 0 ? DateTime.FromFileTimeUtc(t * 10).ToLocalTime() : DateTime.Now
            });
        });
    }

    private static void ChromiumPasswords(BrowserSource src, ImportResult res, string tmp)
    {
        string file = Path.Combine(src.Dir, "Login Data");
        if (!File.Exists(file)) return;

        byte[]? key = ChromiumKey(src.LocalState);
        try
        {
            string copy = CopyDb(file, tmp);
            Query(copy, "SELECT origin_url, username_value, password_value FROM logins", r =>
            {
                if (r.IsDBNull(2)) return;
                string url = r.IsDBNull(0) ? "" : r.GetString(0);
                if (!IsWeb(url)) return;

                byte[] blob = r.GetFieldValue<byte[]>(2);
                char[]? pwd = DecryptChromium(blob, key, res);
                CryptographicOperations.ZeroMemory(blob);
                if (pwd == null || pwd.Length == 0) return;

                res.Logins.Add(new ImportedLogin { Url = url, User = r.IsDBNull(1) ? "" : r.GetString(1), Password = pwd });
            });
        }
        finally
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[]? ChromiumKey(string? localState)
    {
        try
        {
            if (localState == null || !File.Exists(localState)) return null;
            using var doc = JsonDocument.Parse(ReadShared(localState));
            string? b64 = doc.RootElement.GetProperty("os_crypt").GetProperty("encrypted_key").GetString();
            if (b64 == null) return null;
            byte[] enc = Convert.FromBase64String(b64);
            if (enc.Length < 6 || Encoding.ASCII.GetString(enc, 0, 5) != "DPAPI") return null;
            return ProtectedData.Unprotect(enc[5..], null, DataProtectionScope.CurrentUser);
        }
        catch
        {
            return null;
        }
    }

    private static char[]? DecryptChromium(byte[] blob, byte[]? key, ImportResult res)
    {
        if (blob.Length == 0) return null;

        // Fase 8: v10/v11/v20 en Rust (modo "on"); el formato DPAPI antiguo sigue en C#.
        if (RustCore.Active && RustImport.DecryptChromium(blob, key) is { } r)
        {
            switch (r.Result)
            {
                case 0: return r.Plain;
                case 1: res.AppBound++; return null;
                case 2: res.Undecryptable++; return null;
            }
        }

        try
        {
            if (blob.Length > 3 && blob[0] == (byte)'v')
            {
                string prefix = Encoding.ASCII.GetString(blob, 0, 3);
                if (prefix == "v20")
                {
                    // Cifrado "App-Bound" (Chrome 127+): solo el propio Chrome puede descifrarlo.
                    res.AppBound++;
                    return null;
                }
                if ((prefix == "v10" || prefix == "v11") && key != null && blob.Length >= 3 + 12 + 16)
                {
                    byte[] plain = new byte[blob.Length - 3 - 12 - 16];
                    using var aes = new AesGcm(key, 16);
                    aes.Decrypt(blob.AsSpan(3, 12), blob.AsSpan(15, plain.Length), blob.AsSpan(blob.Length - 16), plain);
                    try { return Encoding.UTF8.GetChars(plain); }
                    finally { CryptographicOperations.ZeroMemory(plain); }
                }
                res.Undecryptable++;
                return null;
            }

            byte[] legacy = ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetChars(legacy); }
            finally { CryptographicOperations.ZeroMemory(legacy); }
        }
        catch
        {
            res.Undecryptable++;
            return null;
        }
    }

    private static void FirefoxPlaces(BrowserSource src, ImportResult res, string tmp, bool bookmarks, bool history)
    {
        string copy = CopyDb(Path.Combine(src.Dir, "places.sqlite"), tmp);

        if (bookmarks)
        {
            Query(copy,
                "SELECT p.url, COALESCE(b.title, p.title) FROM moz_bookmarks b JOIN moz_places p ON b.fk = p.id " +
                "WHERE b.type = 1 ORDER BY b.dateAdded", r =>
                {
                    string url = r.GetString(0);
                    if (!IsWeb(url)) return;
                    string title = r.IsDBNull(1) ? "" : r.GetString(1);
                    res.Bookmarks.Add(new Item { Url = url, Title = string.IsNullOrWhiteSpace(title) ? url : title });
                });
        }

        if (history)
        {
            Query(copy,
                "SELECT url, title, last_visit_date FROM moz_places WHERE last_visit_date IS NOT NULL AND hidden = 0 " +
                $"ORDER BY last_visit_date DESC LIMIT {MaxHistory}", r =>
                {
                    string url = r.GetString(0);
                    if (!IsWeb(url)) return;
                    long t = r.IsDBNull(2) ? 0 : r.GetInt64(2);
                    res.History.Add(new Item
                    {
                        Url = url,
                        Title = r.IsDBNull(1) || string.IsNullOrWhiteSpace(r.GetString(1)) ? url : r.GetString(1),
                        Time = t > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(t / 1000).LocalDateTime : DateTime.Now
                    });
                });
        }
    }

    // ───────────── Archivos exportados ─────────────

    /// <summary>CSV exportado por Chrome, Edge, Brave, Firefox, LibreWolf, Opera, Bitwarden, 1Password, etc.</summary>
    public static List<ImportedLogin> ReadPasswordCsv(string path)
    {
        string text = File.ReadAllText(path);
        if (RustCore.Active && RustImport.PasswordCsv(text) is { } fromRust) return fromRust;
        var rows = ParseCsv(text);
        if (rows.Count < 2) throw new InvalidDataException("El archivo está vacío o no es un CSV de contraseñas.");

        var header = rows[0].Select(h => h.Trim().Trim('\uFEFF').ToLowerInvariant()).ToList();
        int Find(params string[] names)
        {
            foreach (var n in names)
            {
                int i = header.IndexOf(n);
                if (i >= 0) return i;
            }
            return -1;
        }

        int iUrl = Find("url", "login_uri", "origin", "origin_url", "website", "web site", "uri", "hostname", "login url");
        int iUser = Find("username", "login_username", "user", "login", "email", "user name");
        int iPass = Find("password", "login_password", "pass");
        if (iUrl < 0 || iPass < 0)
            throw new InvalidDataException("No se encontraron las columnas de dirección y contraseña. ¿Es un CSV de contraseñas?");

        var list = new List<ImportedLogin>();
        for (int r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.Length <= Math.Max(iUrl, iPass)) continue;
            string url = row[iUrl].Trim();
            if (!url.Contains("://")) url = "https://" + url;
            if (!IsWeb(url) || row[iPass].Length == 0) continue;
            list.Add(new ImportedLogin
            {
                Url = url,
                User = iUser >= 0 && iUser < row.Length ? row[iUser] : "",
                Password = row[iPass].ToCharArray()
            });
        }
        return list;
    }

    private static List<string[]> ParseCsv(string text)
    {
        var rows = new List<string[]>();
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                fields.Add(sb.ToString());
                sb.Clear();
                if (fields.Count > 1 || fields[0].Length > 0) rows.Add(fields.ToArray());
                fields.Clear();
            }
            else sb.Append(c);
        }

        if (sb.Length > 0 || fields.Count > 0)
        {
            fields.Add(sb.ToString());
            rows.Add(fields.ToArray());
        }
        sb.Clear();
        return rows;
    }

    /// <summary>Archivo HTML de marcadores (formato Netscape, lo exportan todos los navegadores).</summary>
    public static List<Item> ReadBookmarksHtml(string path)
    {
        string html = File.ReadAllText(path);
        if (RustCore.Active && RustImport.Bookmarks(1, html) is { } fromRust)
        {
            if (fromRust.Count == 0) throw new InvalidDataException("No se encontraron marcadores en el archivo.");
            return fromRust;
        }
        var list = new List<Item>();
        foreach (Match m in Regex.Matches(html, "<A\\s[^>]*HREF=\"([^\"]+)\"[^>]*>(.*?)</A>",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string url = WebUtility.HtmlDecode(m.Groups[1].Value);
            if (!IsWeb(url)) continue;
            string title = WebUtility.HtmlDecode(Regex.Replace(m.Groups[2].Value, "<[^>]+>", "")).Trim();
            list.Add(new Item { Url = url, Title = title.Length == 0 ? url : title });
        }
        if (list.Count == 0) throw new InvalidDataException("No se encontraron marcadores en el archivo.");
        return list;
    }

    // ───────────── Utilidades ─────────────

    private static bool IsWeb(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string CopyDb(string source, string tmp)
    {
        string dest = Path.Combine(tmp, Guid.NewGuid().ToString("N") + ".db");
        CopyShared(source, dest);
        if (File.Exists(source + "-wal")) CopyShared(source + "-wal", dest + "-wal");
        return dest;
    }

    private static void CopyShared(string source, string dest)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    private static void Query(string db, string sql, Action<SqliteDataReader> row)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString();
        using var con = new SqliteConnection(cs);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) row(reader);
    }

    /// <summary>Sobrescribe con ceros y borra (para CSV con contraseñas y copias temporales).</summary>
    public static void SecureDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            long len = new FileInfo(path).Length;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                var zeros = new byte[81920];
                for (long done = 0; done < len; done += zeros.Length)
                    fs.Write(zeros, 0, (int)Math.Min(zeros.Length, len - done));
                fs.Flush(true);
            }
            File.Delete(path);
        }
        catch
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static void SecureDeleteFolder(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir)) SecureDelete(f);
            Directory.Delete(dir, true);
        }
        catch
        {
        }
    }
}
