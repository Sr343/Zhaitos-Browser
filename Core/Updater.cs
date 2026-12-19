// Zhaitos Browser - V79 · Actualizaciones: comprobación, descarga verificada (SHA-256) y aplicación con vuelta atrás.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ZhaidBrowser;

internal sealed class UpdateInfo
{
    public Version Version { get; init; } = new(0, 0);
    public string Url { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public string Notes { get; init; } = "";
    public int Schema { get; init; } = 1;
    public string Channel { get; init; } = "stable";
    public Version MinVersion { get; init; } = new(0, 0);
    public string InstallerType { get; init; } = "cmd-source";
    public long Size { get; init; }
    public string Asset { get; init; } = "";
    public bool HealthCheck { get; init; } = true;
}

internal static class Updater
{
    /// <summary>V136 · Regla permanente de Zhaitos: la actualización está SIEMPRE disponible desde cualquier versión.
    /// No hay ajuste para desactivarla. Las únicas comprobaciones que se mantienen son de seguridad (https, host y SHA-256).</summary>
    internal static readonly bool AlwaysAllowUpdates = true;

    private static readonly string[] CdnHosts =
    {
        "github.com", "objects.githubusercontent.com", "raw.githubusercontent.com", "release-assets.githubusercontent.com"
    };

    private static bool _busy;

    private static HttpClient? _sysHttp;

    /// <summary>V92 · Cliente que usa el proxy de Windows (y tus credenciales), por si la red obliga a pasar por un proxy o firewall.</summary>
    private static HttpClient SystemHttp => _sysHttp ??= new HttpClient(new HttpClientHandler
    {
        UseProxy = true,
        DefaultProxyCredentials = System.Net.CredentialCache.DefaultCredentials
    }) { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>
    /// V92 · Pide la dirección con la conexión propia del navegador (2 intentos si responde error 5xx o se corta)
    /// y, si sigue fallando, la repite por el proxy del sistema. Devuelve la respuesta que haya (aunque sea de error).
    /// </summary>
    private static async Task<HttpResponseMessage> SendResilientAsync(Func<HttpRequestMessage> make)
    {
        HttpResponseMessage? last = null;
        Exception? lastEx = null;
        for (int i = 0; i < 2; i++)
        {
            last?.Dispose();
            last = null;
            try
            {
                using var req = make();
                last = await LibNet.SendAsync(req);
                if ((int)last.StatusCode < 500) return last;
            }
            catch (Exception ex)
            {
                lastEx = ex;
            }
            if (i < 1) await Task.Delay(2000);
        }

        try
        {
            using var req = make();
            var viaProxy = await SystemHttp.SendAsync(req);
            if (viaProxy.IsSuccessStatusCode || last == null)
            {
                last?.Dispose();
                return viaProxy;
            }
            viaProxy.Dispose();
        }
        catch (Exception ex)
        {
            if (last == null) throw new InvalidOperationException(
                "No hubo respuesta ni directa ni por el proxy de Windows.\n\n" + (lastEx ?? ex).Message, lastEx ?? ex);
        }
        return last!;
    }

    /// <summary>V90 · En vez del texto genérico «Response status code...», muestra el código, la dirección y qué revisar.</summary>
    private static void CheckResponse(HttpResponseMessage resp, string what, string url)
    {
        if (resp.IsSuccessStatusCode) return;
        int code = (int)resp.StatusCode;
        string hint = code == 404
            ? "GitHub no encontró el archivo. Revisa que la release esté publicada como «Latest» (no borrador ni pre-release), " +
              "que el repositorio sea público y que el archivo esté adjunto con ese nombre exacto."
            : code == 403 || code == 429
                ? "GitHub rechazó la petición (límite de uso o acceso denegado). Prueba de nuevo en unos minutos."
                : code >= 500
                    ? "GitHub o un firewall/proxy de la red tardó demasiado en responder. Se reintentó y también se probó por el proxy de Windows. Prueba otra red (por ejemplo, datos del móvil) o instala la versión nueva a mano."
                    : "Revisa la dirección y el archivo publicado.";
        throw new InvalidOperationException(what + ": error " + code + " (" + resp.ReasonPhrase + ")\n\nDirección:\n" + url + "\n\n" + hint);
    }

    public static Version Current
    {
        get
        {
            try
            {
                string f = Path.Combine(AppContext.BaseDirectory, ".zhaidbrowser");
                if (File.Exists(f) && Version.TryParse(File.ReadAllText(f).Trim(), out var v)) return v;
            }
            catch
            {
            }

            return new Version(0, 0);
        }
    }

    private static string TempDir => Path.Combine(Path.GetTempPath(), "ZhaidUpdate");

    /// <summary>Al abrir la ventana principal: limpia restos, confirma el arranque y mira si toca buscar actualizaciones.</summary>
    public static void OnStartup(BrowserForm owner)
    {
        try
        {
            if (Directory.Exists(TempDir))
            {
                foreach (var d in Directory.GetDirectories(TempDir))
                    if (DateTime.Now - Directory.GetLastWriteTime(d) > TimeSpan.FromHours(6)) Directory.Delete(d, true);
            }
        }
        catch
        {
        }

        // El instalador espera este archivo para saber que la versión nueva arrancó bien; si no aparece, vuelve a la anterior.
        var boot = new System.Windows.Forms.Timer { Interval = 20000 };
        boot.Tick += (s, e) =>
        {
            boot.Stop();
            boot.Dispose();
            try
            {
                Directory.CreateDirectory(Paths.Data);
                File.WriteAllText(Path.Combine(Paths.Data, "arranque-ok.txt"), Current.ToString());
            }
            catch
            {
            }
        };
        boot.Start();

        var st = Shared.Settings;
        if (string.IsNullOrWhiteSpace(st.UpdateUrl))
        {
            st.UpdateUrl = "https://github.com/Sr343/Zhaitos-Browser/releases/latest/download/zhaid-update.json";
            st.AutoUpdateCheck = true;
            Store.Save("settings.json", st); // DPAPI del usuario de Windows
        }
        if (!st.AutoUpdateCheck) return;
        long last = Math.Max(0, st.LastUpdateCheckUtc);
        if (DateTime.UtcNow - new DateTime(last, DateTimeKind.Utc) < TimeSpan.FromHours(24)) return;
        var delay = new System.Windows.Forms.Timer { Interval = 45000 };
        delay.Tick += (s, e) =>
        {
            delay.Stop();
            delay.Dispose();
            _ = CheckAsync(owner, false);
        };
        delay.Start();
    }

    public static async Task CheckAsync(BrowserForm owner, bool manual)
    {
        if (_busy)
        {
            if (manual) owner.Notify("Ya se está buscando una actualización");
            return;
        }

        var st = Shared.Settings;
        if (string.IsNullOrWhiteSpace(st.UpdateUrl))
        {
            if (manual &&
                owner.AskBig("Actualizaciones",
                    "Todavía no has indicado dónde se publican las versiones de Zhaitos.\n\n" +
                    "Necesitas la dirección https de un archivo zhaid-update.json (por ejemplo, en una release de GitHub). " +
                    "Se genera con el script Publicar-Zhaitos.ps1.", "Configurar ahora", "Cerrar") == 0)
                Configure(owner);
            return;
        }

        _busy = true;
        try
        {
            if (manual) owner.Notify("Buscando actualizaciones…");
            var info = await FetchAsync(st.UpdateUrl);
            st.LastUpdateCheckUtc = DateTime.UtcNow.Ticks;
            Store.Save("settings.json", st);

            if (info == null || info.Version <= Current)
            {
                if (manual) owner.Notify("Zhaitos " + Current + " está al día");
                return;
            }

            if (!manual && info.Version.ToString() == st.SkippedVersion) return;

            string notes = string.IsNullOrWhiteSpace(info.Notes) ? "" : "\n\n" + (info.Notes.Length > 600 ? info.Notes[..600] + "…" : info.Notes);
            int r = owner.AskBig("Actualización disponible · " + info.Version,
                "Versión instalada: " + Current + "\nVersión nueva:     " + info.Version + notes + "\n\n" +
                "Se descarga, se comprueba su integridad (SHA-256) y Zhaitos se cierra para instalarla (1–3 minutos; Windows pedirá permiso de administrador). " +
                "Si la versión nueva no arranca, se vuelve sola a la anterior. Tus datos no se tocan, y las pestañas se restauran si tienes activada esa opción.",
                "Actualizar ahora", "Más tarde", "Omitir esta versión");
            if (r == 2)
            {
                st.SkippedVersion = info.Version.ToString();
                Store.Save("settings.json", st);
                return;
            }

            if (r != 0) return;
            await DownloadAndApplyAsync(owner, info);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            if (manual)
            {
                string detail = ex.Message;
                if (ex.InnerException != null) detail += "\n\n" + ex.InnerException.Message;
                owner.AskBig("No se pudo actualizar", detail, "Cerrar");
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private static async Task<UpdateInfo?> FetchAsync(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("La dirección de actualizaciones debe empezar por https://");

        string sep = string.IsNullOrEmpty(u.Query) ? "?" : "&";
        var fetchUri = new Uri(u.AbsoluteUri + sep + "zb_t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        using var resp = await SendResilientAsync(() =>
        {
            var r = new HttpRequestMessage(HttpMethod.Get, fetchUri);
            r.Headers.TryAddWithoutValidation("User-Agent", "ZhaitosBrowser-Updater/1.0");
            r.Headers.TryAddWithoutValidation("Cache-Control", "no-cache, no-store");
            r.Headers.TryAddWithoutValidation("Pragma", "no-cache");
            return r;
        });
        CheckResponse(resp, "No se pudo leer el manifiesto de actualización (zhaid-update.json)", u.AbsoluteUri);
        string text = (await resp.Content.ReadAsStringAsync()).TrimStart('\uFEFF');
        if (text.Length > 100_000) throw new InvalidOperationException("El manifiesto es demasiado grande");

        var j = JsonNode.Parse(text)?.AsObject() ?? throw new InvalidOperationException("Manifiesto no válido");
        string ver = j["version"]?.ToString() ?? "";
        string dl = j["url"]?.ToString() ?? "";
        string sha = (j["sha256"]?.ToString() ?? "").Trim().ToLowerInvariant();
        if (!Version.TryParse(ver, out var v)) throw new InvalidOperationException("El manifiesto no tiene una versión válida");
        if (!Uri.TryCreate(dl, UriKind.Absolute, out var du) || du.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("La descarga debe ser una dirección https");
        if (!du.Host.Equals(u.Host, StringComparison.OrdinalIgnoreCase) && !CdnHosts.Contains(du.Host, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("La descarga está en un sitio distinto al del manifiesto: " + du.Host);
        if (!Regex.IsMatch(sha, "^[0-9a-f]{64}$"))
            throw new InvalidOperationException("El manifiesto no incluye un SHA-256 válido");

        // V136 · Actualización universal: un esquema o canal desconocido nunca bloquea la actualización.
        int schema = int.TryParse(j["schema"]?.ToString(), out int sc) ? sc : 1;
        if (schema < 1) schema = 1;
        if (schema > 2 && !AlwaysAllowUpdates) throw new InvalidOperationException("El esquema del manifiesto no es compatible: " + schema);
        if (schema > 2) schema = 2;
        string channel = (j["channel"]?.ToString() ?? "stable").Trim().ToLowerInvariant();
        if (channel != "stable" && channel != "beta") channel = "beta";
        Version min = Version.TryParse(j["minVersion"]?.ToString(), out var mv) ? mv : new Version(0, 0);
        string type = (j["installerType"]?.ToString() ?? "cmd-source").Trim().ToLowerInvariant();
        if (type != "cmd-source") type = "cmd-source"; // V136: el instalador universal siempre es .cmd autocontenido
        long size = long.TryParse(j["size"]?.ToString(), out long sz) ? sz : 0;
        if (size < 0 || size > 50_000_000) throw new InvalidOperationException("Tamaño declarado no válido");
        string asset = j["asset"]?.ToString() ?? "";
        if (!string.IsNullOrWhiteSpace(asset) && (asset.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || asset.Contains("..", StringComparison.Ordinal)))
            throw new InvalidOperationException("Nombre de asset no válido");
        bool health = !bool.TryParse(j["healthCheck"]?.ToString(), out bool hc) || hc;
        // minVersion es informativo para clientes antiguos; V2 lo valida. Las releases estables de Zhaitos
        // mantienen minVersion=1.0.0 para que una versión antigua pueda saltar directamente a la actual.
        // V136 · ACTUALIZACIÓN UNIVERSAL (siempre activa): minVersion es solo informativo.
        // Cualquier versión instalada (de la 1 en adelante) puede saltar directamente a la más reciente.
        if (!AlwaysAllowUpdates && schema >= 2 && min > Current)
            throw new InvalidOperationException($"Esta actualización requiere Zhaitos {min} o superior. Versión instalada: {Current}");
        return new UpdateInfo { Version = v, Url = dl, Sha256 = sha, Notes = j["notes"]?.ToString() ?? "", Schema = schema, Channel = channel, MinVersion = min, InstallerType = type, Size = size, Asset = asset, HealthCheck = health };
    }

    private static async Task DownloadAndApplyAsync(BrowserForm owner, UpdateInfo info)
    {
        owner.Notify("Descargando la actualización…");
        string dir = Path.Combine(TempDir, DateTime.Now.ToString("yyyyMMddHHmmss"));
        Directory.CreateDirectory(dir);
        string canonicalName = "Instalar_ZhaitosBrowser_" + info.Version.Major + ".cmd";
        string expectedName = string.IsNullOrWhiteSpace(info.Asset) ? canonicalName : Path.GetFileName(info.Asset);
        // V136: si el asset tiene otro nombre se usa el canónico en lugar de bloquear (la integridad la garantiza el SHA-256).
        if (!expectedName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || (!AlwaysAllowUpdates && info.Schema >= 2 && !expectedName.Equals(canonicalName, StringComparison.Ordinal)))
            expectedName = canonicalName;
        string tempFile = Path.Combine(dir, "update.tmp");
        string file = Path.Combine(dir, expectedName);

        {
            using var resp = await SendResilientAsync(() =>
            {
                var r = new HttpRequestMessage(HttpMethod.Get, info.Url);
                r.Headers.TryAddWithoutValidation("User-Agent", "ZhaitosBrowser-Updater/1.0");
                return r;
            });
            CheckResponse(resp, "No se pudo descargar el instalador de la nueva versión", info.Url);
            byte[] data = await resp.Content.ReadAsByteArrayAsync();
            if (data.Length > 50_000_000) throw new InvalidOperationException("El archivo descargado es demasiado grande");
            if (info.Size > 0 && data.LongLength != info.Size)
                throw new InvalidOperationException($"El tamaño no coincide. Esperado: {info.Size} bytes; recibido: {data.LongLength} bytes");
            await File.WriteAllBytesAsync(tempFile, data);
        }

        string hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(tempFile))).ToLowerInvariant();
        if (hash != info.Sha256)
        {
            try { File.Delete(tempFile); } catch { }
            throw new InvalidOperationException("La integridad no coincide (SHA-256): la actualización se descartó");
        }

        string head = await File.ReadAllTextAsync(tempFile);
        if (!head.StartsWith("<# : batch", StringComparison.Ordinal))
            throw new InvalidOperationException("El archivo descargado no es un instalador de Zhaitos");
        if (!head.Contains("$Version  = '" + info.Version + "'", StringComparison.Ordinal))
            throw new InvalidOperationException("La versión del instalador no coincide con el manifiesto");
        if (!head.Contains("Write-B64 'ZhaidBrowser.csproj'", StringComparison.Ordinal) ||
            !head.Contains("Write-B64 'Program.cs'", StringComparison.Ordinal) ||
            !head.Contains("Write-B64 'BrowserForm.cs'", StringComparison.Ordinal))
            throw new InvalidOperationException("El instalador está incompleto: faltan componentes críticos");
        int resources = Regex.Matches(head, "Write-B64 '[^']+' '[^']+'").Count;
        if (resources < 20) throw new InvalidOperationException("El instalador contiene muy pocos recursos: " + resources);
        File.Move(tempFile, file, true);

        // Señal para el instalador: modo actualización (sin preguntas) y dónde mirar si la versión nueva arrancó.
        await File.WriteAllTextAsync(Path.Combine(dir, "zhaid-update.json"),
            JsonSerializer.Serialize(new { data = Paths.Data, version = info.Version.ToString(), schema = info.Schema, healthCheck = info.HealthCheck, previous = Current.ToString(), stage = "validated" }));

        owner.PersistSession();
        Process.Start(new ProcessStartInfo("cmd.exe")
        {
            Arguments = "/c \"\"" + file + "\"\"",
            UseShellExecute = true,
            WorkingDirectory = dir
        });
        owner.Notify("Actualizando… Zhaitos se cerrará al instalar");
    }

    public static void Configure(BrowserForm owner)
    {
        var st = Shared.Settings;
        string? url = PromptText(owner, "Actualizaciones",
            "Dirección https del archivo zhaid-update.json donde publicas las versiones.\nDéjala vacía para desactivar las actualizaciones.",
            st.UpdateUrl);
        if (url == null) return;
        url = url.Trim();
        if (url.Length > 0 && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps))
        {
            owner.Ask("Actualizaciones", "La dirección debe empezar por https://", "Aceptar");
            return;
        }

        st.UpdateUrl = url;
        st.SkippedVersion = "";
        if (url.Length > 0)
            st.AutoUpdateCheck = owner.Ask("Actualizaciones", "¿Buscar versiones nuevas automáticamente (una vez al día)?", "Sí", "No") == 0;
        Store.Save("settings.json", st);
        owner.Notify(url.Length == 0 ? "Actualizaciones desactivadas" : "Actualizaciones configuradas · usa «Buscar actualizaciones»");
    }

    private static string? PromptText(IWin32Window owner, string title, string message, string initial)
    {
        using var f = Ui.DarkForm(title, Ui.S(720), Ui.S(300));
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false;
        var msg = new Label
        {
            Text = message, Dock = DockStyle.Top, Height = Ui.S(80),
            Padding = new Padding(Ui.S(18), Ui.S(14), Ui.S(18), 0), ForeColor = Ui.Fg, Font = Ui.Mono(10)
        };
        var box = new TextBox { Font = Ui.Mono(10), Text = initial ?? "" };
        var field = new Panel
        {
            Dock = DockStyle.Top, Height = Ui.S(56), BackColor = Ui.Bg,
            Padding = new Padding(Ui.S(18), Ui.S(8), Ui.S(18), Ui.S(6))
        };
        field.Controls.Add(Ui.InputBox(box));

        string? result = null;
        var row = Ui.ButtonRow(rightToLeft: true);
        var ok = Ui.DialogButton("Aceptar", () =>
        {
            result = box.Text;
            f.Close();
        }, primary: true);
        var cancel = Ui.DialogButton("Cancelar", () => f.Close());
        row.Controls.Add(ok);
        row.Controls.Add(cancel);
        f.AcceptButton = ok;
        f.CancelButton = cancel;

        f.Controls.Add(field);
        f.Controls.Add(msg);
        f.Controls.Add(Ui.DialogHeader(title));
        f.Controls.Add(row);
        f.Shown += (s, e) => box.Focus();
        f.ShowDialog(owner);
        return result;
    }
}
