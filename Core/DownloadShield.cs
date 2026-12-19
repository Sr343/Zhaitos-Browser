// Zhaitos Browser - V79 · Escudo de descargas: historial, sitios permitidos y análisis con el antivirus de Windows.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal enum ScanState { None, Pending, Clean, Threat, Unavailable, Removed }

internal sealed class ShieldEntry
{
    public DateTime When { get; set; } = DateTime.Now;
    public string Action { get; set; } = "";
    public string Host { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>Historial de decisiones del Escudo. Solo guarda sitio, nombre de archivo y dirección sin parámetros.</summary>
internal static class ShieldLog
{
    private const string StoreFile = "shield-downloads.json";
    private static readonly List<ShieldEntry> Items = Store.Load<List<ShieldEntry>>(StoreFile);

    public static IReadOnlyList<ShieldEntry> All => Items;

    public static void Add(string action, string host, string file, string url)
    {
        string? clean = RustFiles.CleanLogUrl(url ?? "");
        if (clean == null)
        {
            clean = url ?? "";
            int q = clean.IndexOfAny(new[] { '?', '#' });
            if (q >= 0) clean = clean[..q];
            if (clean.Length > 300) clean = clean[..300];
        }
        Items.Insert(0, new ShieldEntry { Action = action, Host = host ?? "", FileName = file ?? "", Url = clean });
        if (Items.Count > 300) Items.RemoveRange(300, Items.Count - 300);
        Store.Save(StoreFile, Items);
    }

    public static void Clear()
    {
        Items.Clear();
        Store.Save(StoreFile, Items);
    }
}

/// <summary>Analiza lo descargado con el antivirus de Windows (Microsoft Defender) en el propio equipo.
/// No se envía ningún archivo a servicios externos.</summary>
internal static class DownloadScanner
{
    private static string? FindDefender()
    {
        try
        {
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string platform = Path.Combine(pd, "Microsoft", "Windows Defender", "Platform");
            if (Directory.Exists(platform))
            {
                string? best = Directory.GetDirectories(platform)
                    .Select(d => (Dir: d, Ver: ParseVer(Path.GetFileName(d))))
                    .OrderByDescending(x => x.Ver)
                    .Select(x => Path.Combine(x.Dir, "MpCmdRun.exe"))
                    .FirstOrDefault(File.Exists);
                if (best != null) return best;
            }

            string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
            if (File.Exists(pf)) return pf;
        }
        catch
        {
        }

        return null;
    }

    private static Version ParseVer(string name)
    {
        string head = name.Split('-')[0];
        return Version.TryParse(head, out var v) ? v : new Version(0, 0);
    }

    public static async Task<(ScanState State, string Note)> ScanAsync(string path)
    {
        string? exe = FindDefender();
        if (exe == null) return (ScanState.Unavailable, "Antivirus de Windows no encontrado");
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                Arguments = "-Scan -ScanType 3 -File \"" + path + "\" -DisableRemediation",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return (ScanState.Unavailable, "No se pudo iniciar el análisis");
            var outTask = p.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return (ScanState.Unavailable, "El análisis tardó demasiado");
            }

            string output = await outTask;
            if (p.ExitCode == 0) return (ScanState.Clean, "Sin amenazas (antivirus de Windows)");
            // Un fallo del servicio (p. ej. desactivado por otro antivirus) también termina con código distinto de 0 e indica un HRESULT.
            if (RustFiles.HasHresult(output) ?? Regex.IsMatch(output, @"0x[0-9A-Fa-f]{8}"))
                return (ScanState.Unavailable, "El antivirus de Windows no pudo analizarlo (puede estar desactivado por otro antivirus)");
            return (ScanState.Threat, "El antivirus de Windows detectó una amenaza");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            return (ScanState.Unavailable, "No se pudo analizar");
        }
    }

    public static string Sha256Of(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static string Quarantine(string path)
    {
        string dir = Path.Combine(Paths.Data, "Cuarentena");
        Directory.CreateDirectory(dir);
        string name = RustFiles.SafeName(Path.GetFileName(path)) ?? Path.GetFileName(path);
        string dest = Path.Combine(dir, name + ".bloqueado");
        for (int i = 1; File.Exists(dest); i++) dest = Path.Combine(dir, name + "." + i + ".bloqueado");
        File.Move(path, dest);
        return dest;
    }

    /// <summary>Se ejecuta al terminar una descarga. <paramref name="log"/> = false en modo privado (no deja rastro).</summary>
    public static async Task RunAsync(DownloadItem it, Action<string>? notify, bool log)
    {
        if (!Shared.Settings.ScanDownloads) return;
        it.Scan = ScanState.Pending;
        string host = "";
        try { host = new Uri(it.Source).Host; } catch { }
        try
        {
            await Task.Delay(1500); // el antivirus residente suele actuar primero
            string path = it.FilePath;
            if (!File.Exists(path))
            {
                it.Scan = ScanState.Removed;
                it.ScanNote = "El archivo desapareció: lo eliminó el antivirus";
                if (log) ShieldLog.Add("Eliminada por el antivirus", host, it.Name, it.Source);
                notify?.Invoke("Escudo: el antivirus eliminó " + it.Name);
                return;
            }

            try
            {
                var info = await Task.Run(() => RustFiles.Inspect(path));
                if (info is { } i)
                {
                    it.Sha256 = i.Item1;
                    if (i.Item2.HasFlag(RustFiles.Risk.ContentExecutable))
                    {
                        it.DisguisedExecutable = true;
                        if (log) ShieldLog.Add("Ejecutable disfrazado", host, it.Name, it.Source);
                        notify?.Invoke("Escudo: " + it.Name + " es un programa con extensión engañosa");
                    }
                }
                else it.Sha256 = await Task.Run(() => Sha256Of(path));
            }
            catch { }
            var (state, note) = await ScanAsync(path);
            if (!File.Exists(path) && state != ScanState.Clean)
            {
                it.Scan = ScanState.Removed;
                it.ScanNote = "El archivo desapareció: lo eliminó el antivirus";
                if (log) ShieldLog.Add("Eliminada por el antivirus", host, it.Name, it.Source);
                notify?.Invoke("Escudo: el antivirus eliminó " + it.Name);
                return;
            }

            it.ScanNote = it.DisguisedExecutable ? note + " · ATENCIÓN: es un programa con extensión engañosa" : note;
            if (state == ScanState.Threat)
            {
                try { it.FilePath = Quarantine(path); } catch (Exception ex) { Program.Log(ex); }
                it.Scan = ScanState.Threat;
                if (log) ShieldLog.Add("AMENAZA · movida a cuarentena", host, it.Name, it.Source);
                notify?.Invoke("Escudo: amenaza detectada en " + it.Name + " · movida a cuarentena");
            }
            else
            {
                it.Scan = state;
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            it.Scan = ScanState.Unavailable;
            it.ScanNote = "No se pudo completar el análisis";
        }
        finally
        {
            if (log) DownloadCenter.Persist();
        }
    }

    /// <summary>Modo privado: la descarga no aparece en el panel ni en el historial, pero se analiza igualmente.</summary>
    public static void WatchPrivate(CoreWebView2DownloadOperation op, string path, Action<string> notify)
    {
        var it = new DownloadItem { Name = Path.GetFileName(path), Source = op.Uri ?? "", FilePath = path };
        op.StateChanged += (s, a) =>
        {
            try
            {
                if (op.State == CoreWebView2DownloadState.Completed)
                {
                    if (!string.IsNullOrEmpty(op.ResultFilePath)) it.FilePath = op.ResultFilePath;
                    _ = RunAsync(it, notify, false);
                }
            }
            catch
            {
            }
        };
    }
}

/// <summary>Ventana del Escudo: historial de decisiones, modo, análisis y sitios permitidos.</summary>
internal static class ShieldDialog
{
    private static string ModeName() => Shared.Settings.DownloadShield switch
    {
        "strict" => "ESTRICTO (todo requiere permiso)",
        "ask" => "RIESGOSAS (solo ejecutables piden permiso)",
        _ => "LIBRE (sin control)"
    };

    public static void Show(BrowserForm owner)
    {
        var f = Ui.DarkForm("Escudo de descargas", Ui.S(1000), Ui.S(560));
        var list = Ui.DarkList();
        var note = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(58), ForeColor = Ui.Dim, Font = Ui.Mono(9),
            Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(12), 0)
        };
        Button? scanBtn = null, modeBtn = null;

        void Refill()
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var e in ShieldLog.All)
                list.Items.Add($"{e.When:dd/MM HH:mm}  {e.Action,-32} {e.Host,-28} {e.FileName}");
            if (list.Items.Count == 0) list.Items.Add("(sin eventos todavía)");
            list.EndUpdate();
            note.Text = "Modo: " + ModeName() + Environment.NewLine +
                        "Análisis con el antivirus de Windows: " + (Shared.Settings.ScanDownloads ? "SÍ" : "NO") +
                        "  ·  Sitios con descargas permitidas: " + Shared.Settings.DownloadAllowedSites.Count + Environment.NewLine +
                        "Solo se guarda el sitio, el nombre del archivo y la dirección sin parámetros.";
            if (scanBtn != null) scanBtn.Text = "Análisis: " + (Shared.Settings.ScanDownloads ? "SÍ" : "NO");
        }

        var row = Ui.ButtonRow();
        modeBtn = Ui.DialogButton("Cambiar modo", () =>
        {
            Shared.Settings.DownloadShield = Shared.Settings.DownloadShield == "strict" ? "ask" : Shared.Settings.DownloadShield == "ask" ? "off" : "strict";
            Store.Save("settings.json", Shared.Settings);
            Refill();
        });
        scanBtn = Ui.DialogButton("Análisis", () =>
        {
            Shared.Settings.ScanDownloads = !Shared.Settings.ScanDownloads;
            Store.Save("settings.json", Shared.Settings);
            Refill();
        });
        row.Controls.Add(modeBtn);
        row.Controls.Add(scanBtn);
        row.Controls.Add(Ui.DialogButton("Sitios permitidos…", () => Sites(f, Refill)));
        row.Controls.Add(Ui.DialogButton("Vaciar historial", () => { ShieldLog.Clear(); Refill(); }));
        row.Controls.Add(Ui.DialogButton("Cerrar", () => f.Close(), primary: true));

        f.Controls.Add(list);
        f.Controls.Add(note);
        f.Controls.Add(Ui.DialogHeader("Escudo de descargas"));
        f.Controls.Add(row);
        Refill();
        f.ShowDialog(owner);
    }

    private static void Sites(Form owner, Action onChange)
    {
        var f = Ui.DarkForm("Sitios con descargas permitidas", Ui.S(560), Ui.S(420));
        var list = Ui.DarkList();

        void Refill()
        {
            list.Items.Clear();
            foreach (var s in Shared.Settings.DownloadAllowedSites) list.Items.Add(s);
            if (list.Items.Count == 0) list.Items.Add("(ninguno)");
        }

        var row = Ui.ButtonRow();
        row.Controls.Add(Ui.DialogButton("Quitar seleccionado", () =>
        {
            if (list.SelectedItem is string s && Shared.Settings.DownloadAllowedSites.Remove(s))
            {
                Store.Save("settings.json", Shared.Settings);
                ShieldLog.Add("Sitio revocado", s, "", "");
                Refill();
                onChange();
            }
        }));
        row.Controls.Add(Ui.DialogButton("Cerrar", () => f.Close(), primary: true));
        f.Controls.Add(list);
        f.Controls.Add(Ui.DialogHeader("Sitios con descargas permitidas"));
        f.Controls.Add(row);
        Refill();
        f.ShowDialog(owner);
    }
}
