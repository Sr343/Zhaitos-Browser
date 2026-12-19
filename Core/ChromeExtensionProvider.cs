using System.IO.Compression;
using System.Text.Json;
using Microsoft.Web.WebView2.WinForms;

namespace ZhaidBrowser;

internal sealed record ChromeExtensionResult(string Id, string Name, string Description, string StoreUrl, string ImageUrl);

internal static class ChromeExtensionProvider
{
    private const string Store = "https://chromewebstore.google.com";
    private const long MaxCrx = 80L * 1024 * 1024;
    private const long MaxExpanded = 250L * 1024 * 1024;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    public static Uri SearchPage(string query) => new($"{Store}/search/{Uri.EscapeDataString(query.Trim())}");

    // V137 · Búsqueda robusta: nunca se queda colgada.
    // 1) ID o enlace directo  2) HTTP directo (sin motor web)  3) motor web con límite de tiempo y perfil Principal.
    public static async Task<IReadOnlyList<ChromeExtensionResult>> SearchAsync(WebView2 browser, string query, IProgress<string>? stage = null)
    {
        query = query.Trim(); if (query.Length < 2) return [];
        var direct = System.Text.RegularExpressions.Regex.Match(query, "(?<![a-p])([a-p]{32})(?![a-p])");
        if (direct.Success)
        {
            string id = direct.Groups[1].Value;
            return [new ChromeExtensionResult(id, "Extensión " + id, "Instalación directa por ID / enlace de Chrome Web Store.", $"{Store}/detail/{id}", "")];
        }
        try
        {
            stage?.Report("Consultando Chrome Web Store (conexión directa)...");
            var rows = await SearchHttpAsync(query).WaitAsync(TimeSpan.FromSeconds(15));
            if (rows.Count > 0) return rows;
        }
        catch (Exception ex) { Program.Log(ex); }
        stage?.Report("Conexión directa sin resultados · probando con el motor web...");
        return await SearchEngineAsync(browser, query).WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task<IReadOnlyList<ChromeExtensionResult>> SearchHttpAsync(string query)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, SearchPage(query) + "?hl=es");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/132.0.0.0 Safari/537.36");
        req.Headers.AcceptLanguage.ParseAdd("es-ES,es;q=0.9,en;q=0.8");
        req.Headers.TryAddWithoutValidation("Cookie", "SOCS=CAI; CONSENT=YES+");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var res = await Http.SendAsync(req, cts.Token);
        if (!res.IsSuccessStatusCode) return [];
        string html = await res.Content.ReadAsStringAsync(cts.Token);
        var list = new List<ChromeExtensionResult>(); var seen = new HashSet<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, @"/detail/([^/""'?#\\<>\s]+)/([a-p]{32})"))
        {
            string id = m.Groups[2].Value; if (!seen.Add(id)) continue;
            string slug = Uri.UnescapeDataString(m.Groups[1].Value).Replace('-', ' ').Trim();
            string name = slug.Length == 0 ? "Extensión " + id : System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(slug);
            list.Add(new ChromeExtensionResult(id, name, "Resultado de Chrome Web Store · pulsa VER FICHA para la descripción completa.", $"{Store}/detail/{m.Groups[1].Value}/{id}", ""));
            if (list.Count >= 30) break;
        }
        return list;
    }

    private static async Task<IReadOnlyList<ChromeExtensionResult>> SearchEngineAsync(WebView2 browser, string query)
    {
        if (!browser.IsHandleCreated) browser.CreateControl();
        if (browser.CoreWebView2 == null)
            await ExtensionRuntime.AttachToMainProfileAsync(browser).WaitAsync(TimeSpan.FromSeconds(15));
        var done = new TaskCompletionSource<bool>();
        void Completed(object? s, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e.IsSuccess);
        browser.CoreWebView2.NavigationCompleted += Completed;
        try
        {
            browser.CoreWebView2.Navigate(SearchPage(query).ToString());
            var nav = await Task.WhenAny(done.Task, Task.Delay(15000));
            if (nav != done.Task || !await done.Task) throw new IOException("Chrome Web Store no terminó de cargar la búsqueda.");
            const string script = """
(() => {
  const out=[], seen=new Set();
  for (const a of document.querySelectorAll('a[href*="/detail/"]')) {
    const href=a.href||''; const m=href.match(/\/detail\/[^/]+\/([a-p]{32})(?:[/?#]|$)/i);
    if(!m||seen.has(m[1])) continue; seen.add(m[1]);
    const root=a.closest('div,section,article')||a;
    const img=root.querySelector('img');
    const text=(root.innerText||a.innerText||'').replace(/\s+/g,' ').trim();
    const name=(a.getAttribute('aria-label')||a.title||a.innerText||text.split('  ')[0]||'Extensión').trim().slice(0,120);
    out.push({id:m[1],name,description:text.slice(0,260),storeUrl:href,imageUrl:img?img.src:''});
    if(out.length>=30) break;
  }
  return out;
})()
""";
            // La tienda dibuja con JavaScript: se reintenta hasta 6 veces en lugar de una espera fija.
            for (int i = 0; i < 6; i++)
            {
                await Task.Delay(1200);
                string json = await browser.CoreWebView2.ExecuteScriptAsync(script);
                if (string.IsNullOrWhiteSpace(json) || json == "null" || json == "undefined") continue;
                var rows = JsonSerializer.Deserialize<List<ChromeExtensionResult>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
                if (rows.Count > 0) return rows;
            }
            return [];
        }
        finally { browser.CoreWebView2.NavigationCompleted -= Completed; }
    }

    public static async Task<Microsoft.Web.WebView2.Core.CoreWebView2BrowserExtension> InstallAsync(ChromeExtensionResult item, IProgress<int>? progress = null)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(item.Id, "^[a-p]{32}$")) throw new InvalidDataException("ID de Chrome Web Store no válido.");
        string temp = Path.Combine(Path.GetTempPath(), "ZhaitosCrx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string crx = Path.Combine(temp, "extension.crx"); string unpack = Path.Combine(temp, "unpacked");
        try
        {
            string url = "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=132.0.0.0&acceptformat=crx2,crx3&x=id%3D" + item.Id + "%26installsource%3Dondemand%26uc";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/132.0.0.0 Safari/537.36");
            using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Chrome rechazó el paquete ({(int)res.StatusCode}).");
            long? totalExpected = res.Content.Headers.ContentLength;
            await using (var input = await res.Content.ReadAsStreamAsync()) await using (var output = File.Create(crx))
            { byte[] buf=new byte[81920]; long total=0; int n; while((n=await input.ReadAsync(buf))>0){ total+=n; if(total>MaxCrx) throw new InvalidDataException("El paquete supera 80 MB."); await output.WriteAsync(buf.AsMemory(0,n)); int pct = totalExpected is > 0 ? (int)Math.Clamp(total * 60 / totalExpected.Value, 0, 60) : (int)Math.Min(60, total / 262144); progress?.Report(pct); } }
            progress?.Report(65); ExtractCrx(crx, unpack); progress?.Report(80);
            string root = FindManifest(unpack); var manifest = ExtensionValidator.Validate(root);
            var installed = await ExtensionManager.InstallAsync(root, "chrome-" + item.Id); progress?.Report(100); return installed;
        }
        finally { try { Directory.Delete(temp,true); } catch { } }
    }

    private static void ExtractCrx(string path, string destination)
    {
        string zipPath = Path.Combine(Path.GetDirectoryName(path)!, "payload.zip");
        long declaredOffset;
        using (var fs = File.OpenRead(path))
        using (var br = new BinaryReader(fs))
        {
            byte[] magic = br.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != 'C' || magic[1] != 'r' || magic[2] != '2' || magic[3] != '4')
                throw new InvalidDataException("El servidor no devolvió un CRX válido.");
            uint version = br.ReadUInt32();
            if (version == 2)
            {
                uint pub = br.ReadUInt32(), sig = br.ReadUInt32();
                declaredOffset = 16L + pub + sig;
            }
            else if (version == 3)
            {
                uint header = br.ReadUInt32();
                declaredOffset = 12L + header;
            }
            else throw new InvalidDataException("Versión CRX no compatible.");
            if (declaredOffset < 12 || declaredOffset >= fs.Length) throw new InvalidDataException("Cabecera CRX dañada.");
            long zipOffset = FindZipStart(fs, declaredOffset);
            fs.Position = zipOffset;
            using var output = File.Create(zipPath);
            fs.CopyTo(output);
        }

        Directory.CreateDirectory(destination);
        using var zip = ZipFile.OpenRead(zipPath);
        string root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        long expanded = 0; int count = 0;
        foreach (var e in zip.Entries)
        {
            if (++count > 15000) throw new InvalidDataException("Demasiados archivos.");
            string target = Path.GetFullPath(Path.Combine(destination, e.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Ruta insegura en CRX.");
            if (string.IsNullOrEmpty(e.Name)) { Directory.CreateDirectory(target); continue; }
            string ext = Path.GetExtension(target).ToLowerInvariant();
            if (ext is ".exe" or ".msi" or ".cmd" or ".bat" or ".ps1" or ".dll" or ".vbs" or ".scr")
                throw new InvalidDataException("El paquete CRX contiene ejecutables no permitidos.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var entryStream = e.Open();
            using var outStream = File.Create(target);
            byte[] buf = new byte[81920];
            int n;
            while ((n = entryStream.Read(buf)) > 0)
            {
                expanded += n;
                if (expanded > MaxExpanded) throw new InvalidDataException("Paquete extraído demasiado grande.");
                outStream.Write(buf, 0, n);
            }
        }
    }

    private static long FindZipStart(FileStream fs, long declaredOffset)
    {
        if (HasZipSignature(fs, declaredOffset)) return declaredOffset;
        long end = Math.Min(fs.Length - 4, declaredOffset + 1024 * 1024);
        byte[] window = new byte[64 * 1024];
        long pos = Math.Max(0, declaredOffset - 32);
        while (pos <= end)
        {
            fs.Position = pos; int read = fs.Read(window, 0, (int)Math.Min(window.Length, fs.Length - pos));
            for (int i = 0; i <= read - 4; i++)
                if (window[i] == 0x50 && window[i + 1] == 0x4B && window[i + 2] == 0x03 && window[i + 3] == 0x04)
                    return pos + i;
            if (read < 4) break; pos += read - 3;
        }
        throw new InvalidDataException("No se encontró el inicio ZIP dentro del CRX.");
    }

    private static bool HasZipSignature(FileStream fs, long offset)
    {
        if (offset < 0 || offset + 4 > fs.Length) return false;
        fs.Position = offset; Span<byte> b = stackalloc byte[4];
        return fs.Read(b) == 4 && b[0] == 0x50 && b[1] == 0x4B && b[2] == 0x03 && b[3] == 0x04;
    }

    private static string FindManifest(string folder)
    {
        if(File.Exists(Path.Combine(folder,"manifest.json"))) return folder;
        var hits=Directory.GetFiles(folder,"manifest.json",SearchOption.AllDirectories); if(hits.Length!=1) throw new InvalidDataException("El CRX no contiene un manifest.json único."); return Path.GetDirectoryName(hits[0])!;
    }
}
