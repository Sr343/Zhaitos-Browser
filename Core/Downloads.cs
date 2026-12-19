// Zhaitos Browser - Panel de descargas (Ctrl+J).
// Los eventos de descarga solo apuntan cifras en memoria. La ventana se refresca cada medio segundo
// únicamente mientras está abierta; cerrada, no hay ningún temporizador.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal enum DownloadStatus { Active, Done, Failed, Cancelled, Missing }

internal sealed class DownloadItem
{
    public string Name { get; init; } = "";
    public string Source { get; init; } = "";
    public string FilePath { get; set; } = "";
    public long Received { get; set; }
    public long Total { get; set; } = -1;
    public DownloadStatus Status { get; set; } = DownloadStatus.Active;
    public CoreWebView2DownloadOperation? Op { get; init; }
    public DateTime When { get; set; } = DateTime.Now;
    public DownloadStatus? LastStoredStatus { get; set; }
    public bool WasMissing { get; set; }
    /// <summary>Fase 5 · El contenido es ejecutable aunque la extension parezca inofensiva (detectado en Rust).</summary>
    public bool DisguisedExecutable { get; set; }
    /// <summary>V79 · Resultado del análisis con el antivirus de Windows.</summary>
    public ScanState Scan { get; set; } = ScanState.None;
    public string ScanNote { get; set; } = "";
    public string Sha256 { get; set; } = "";

    public void MarkCancelled() => Status = DownloadStatus.Cancelled;

    public static string Size(long bytes)
    {
        if (bytes < 0) return "?";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        string num = i == 0 ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.0", CultureInfo.InvariantCulture);
        return num + " " + units[i];
    }

    public override string ToString()
    {
        int pct = Status == DownloadStatus.Done ? 100
            : Total > 0 ? (int)Math.Min(100, Received * 100 / Total) : -1;
        int filled = pct < 0 ? 0 : pct * 12 / 100;
        string bar = "[" + new string('█', filled) + new string('░', 12 - filled) + "]";
        string state = Status switch
        {
            DownloadStatus.Done => "listo  " + Size(Received),
            DownloadStatus.Failed => "interrumpida",
            DownloadStatus.Cancelled => "cancelada",
            DownloadStatus.Missing => "archivo eliminado",
            _ => pct >= 0 ? $"{pct,3}%  {Size(Received)}/{Size(Total)}" : Size(Received)
        };
        if (Status == DownloadStatus.Done && WasMissing) state += "  [recuperado]";
        string scan = Scan switch
        {
            ScanState.Pending => "  [analizando…]",
            ScanState.Clean => "  [✓ limpio]",
            ScanState.Threat => "  [✕ AMENAZA · cuarentena]",
            ScanState.Removed => "  [eliminado por el antivirus]",
            ScanState.Unavailable => "  [sin analizar]",
            _ => ""
        };
        return $"{bar} {state,-26} {Name}{scan}";
    }
}

internal static class DownloadCenter
{
    private sealed class DownloadRecord
    {
        public string Name { get; set; } = "";
        public string Source { get; set; } = "";
        public string FilePath { get; set; } = "";
        public long Received { get; set; }
        public long Total { get; set; } = -1;
        public DownloadStatus Status { get; set; }
        public ScanState Scan { get; set; }
        public string ScanNote { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public DateTime When { get; set; }
        public bool WasMissing { get; set; }
    }
    private static string HistoryFile => Path.Combine(Paths.Data, "downloads-history.json");
    private static readonly List<DownloadItem> Items = LoadHistory();
    private static List<DownloadItem> LoadHistory()
    {
        try
        {
            if (!File.Exists(HistoryFile)) return new();
            var rows = JsonSerializer.Deserialize<List<DownloadRecord>>(File.ReadAllText(HistoryFile)) ?? new();
            return rows.Take(200).Select(r => new DownloadItem
            {
                Name = r.Name, Source = r.Source, FilePath = r.FilePath, Received = r.Received, Total = r.Total,
                Status = r.Status == DownloadStatus.Active ? DownloadStatus.Failed : r.Status, Scan = r.Scan,
                ScanNote = r.ScanNote, Sha256 = r.Sha256, When = r.When, WasMissing = r.WasMissing || r.Status == DownloadStatus.Missing
            }).ToList();
        }
        catch (Exception ex) { Program.Log(ex); return new(); }
    }
    private static void SaveHistory()
    {
        try
        {
            Directory.CreateDirectory(Paths.Data);
            var rows = Items.Where(x => x.Status != DownloadStatus.Active).Take(200).Select(x => new DownloadRecord
            {
                Name=x.Name, Source=x.Source, FilePath=x.FilePath, Received=x.Received, Total=x.Total, Status=x.Status,
                Scan=x.Scan, ScanNote=x.ScanNote, Sha256=x.Sha256, When=x.When, WasMissing=x.WasMissing || x.Status == DownloadStatus.Missing
            }).ToList();
            string json = JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true });
            string temp = HistoryFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, HistoryFile, true);
        }
        catch (Exception ex) { Program.Log(ex); }
    }
    internal static void Persist() => SaveHistory();
    private static void RefreshPresence()
    {
        bool changed = false;
        foreach (var x in Items.Where(x => x.Status != DownloadStatus.Active))
        {
            bool exists = !string.IsNullOrWhiteSpace(x.FilePath) && File.Exists(x.FilePath);
            if (!exists && x.Status == DownloadStatus.Done)
            {
                x.LastStoredStatus = DownloadStatus.Done; x.Status = DownloadStatus.Missing; x.WasMissing = true; changed = true;
            }
            else if (exists && x.Status == DownloadStatus.Missing)
            {
                x.Status = x.LastStoredStatus ?? DownloadStatus.Done; x.LastStoredStatus = null; changed = true;
            }
        }
        if (changed) SaveHistory();
    }
    private static Form? _win;
    /// <summary>Aviso breve en la ventana que inició la última descarga.</summary>
    public static Action<string>? Notify;

    public static DownloadItem Track(CoreWebView2DownloadOperation op, string path)
    {
        var it = new DownloadItem { Name = Path.GetFileName(path), Source = op.Uri, FilePath = path, Op = op };
        Items.Insert(0, it);
        while (Items.Count > 200)
        {
            int idx = Items.FindLastIndex(x => x.Status != DownloadStatus.Active);
            if (idx < 0) break;
            Items.RemoveAt(idx);
        }

        op.BytesReceivedChanged += (s, a) =>
        {
            it.Received = (long)op.BytesReceived;
            it.Total = op.TotalBytesToReceive is ulong total && total <= long.MaxValue ? (long)total : -1;
        };
        op.StateChanged += (s, a) =>
        {
            try
            {
                it.Received = (long)op.BytesReceived;
                if (it.Status == DownloadStatus.Cancelled) return;
                switch (op.State)
                {
                    case CoreWebView2DownloadState.Completed:
                        it.Status = DownloadStatus.Done;
                        if (!string.IsNullOrEmpty(op.ResultFilePath)) it.FilePath = op.ResultFilePath;
                        _ = DownloadScanner.RunAsync(it, Notify, true);
                        SaveHistory();
                        break;
                    case CoreWebView2DownloadState.Interrupted:
                        it.Status = op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled
                            ? DownloadStatus.Cancelled : DownloadStatus.Failed;
                        SaveHistory();
                        break;
                }
            }
            catch
            {
            }
        };
        return it;
    }

    public static void ShowWindow(BrowserForm owner)
    {
        RefreshPresence();
        if (_win != null && !_win.IsDisposed)
        {
            if (_win.WindowState == FormWindowState.Minimized) _win.WindowState = FormWindowState.Normal;
            _win.Activate();
            return;
        }

        var f = Ui.DarkForm("Descargas", Ui.S(900), Ui.S(480));
        _win = f;

        var list = Ui.DarkList();
        var note = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(32), ForeColor = Ui.Dim, Font = Ui.Mono(9),
            Padding = new Padding(Ui.S(12), Ui.S(8), 0, 0),
            Text = "Se guardan en tu carpeta Descargas. Cada archivo se analiza con el antivirus de Windows al terminar; los ejecutables piden confirmación antes de abrirse."
        };

        DownloadItem? Sel() => list.SelectedItem as DownloadItem;

        void Refill()
        {
            int sel = list.SelectedIndex;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var it in Items) list.Items.Add(it);
            if (list.Items.Count > 0) list.SelectedIndex = Math.Clamp(sel, 0, list.Items.Count - 1);
            list.EndUpdate();
        }

        var timer = new System.Windows.Forms.Timer { Interval = 500 };
        timer.Tick += (s, e) =>
        {
            RefreshPresence();
            if (list.Items.Count != Items.Count) Refill();
            else list.Invalidate();
        };
        f.FormClosed += (s, e) =>
        {
            timer.Stop();
            timer.Dispose();
        };

        var row = Ui.ButtonRow();
        row.Controls.Add(Ui.DialogButton("Abrir", () => OpenItem(owner, Sel()), primary: true));
        row.Controls.Add(Ui.DialogButton("Mostrar en carpeta", () => ShowInFolder(Sel())));
        row.Controls.Add(Ui.DialogButton("Detalles", () => ShowDetails(owner, Sel())));
        row.Controls.Add(Ui.DialogButton("Escudo…", () => ShieldDialog.Show(owner)));
        row.Controls.Add(Ui.DialogButton("Cancelar descarga", () =>
        {
            var it = Sel();
            if (it is { Status: DownloadStatus.Active })
            {
                try { it.Op?.Cancel(); } catch { }
            }
        }));
        row.Controls.Add(Ui.DialogButton("Quitar", () =>
        {
            var it = Sel();
            if (it != null && it.Status != DownloadStatus.Active)
            {
                Items.Remove(it);
                SaveHistory();
                Refill();
            }
        }));
        row.Controls.Add(Ui.DialogButton("Cerrar", () => f.Close()));

        f.Controls.Add(list);
        f.Controls.Add(note);
        f.Controls.Add(Ui.DialogHeader("Descargas"));
        f.Controls.Add(row);

        Refill();
        timer.Start();
        f.Show(owner);
    }

    private static void OpenItem(BrowserForm owner, DownloadItem? it)
    {
        if (it == null) return;
        if (it.Scan == ScanState.Threat)
        {
            owner.Ask("Escudo", "El antivirus de Windows detectó una amenaza en este archivo. Zhaitos no lo abrirá.\n\nSe movió a la carpeta de cuarentena de Zhaitos (termina en .bloqueado).", "Aceptar");
            return;
        }

        if (it.Status == DownloadStatus.Missing || !File.Exists(it.FilePath))
        {
            it.Status = DownloadStatus.Missing; SaveHistory();
            owner.Ask("Descarga", "El archivo ya no existe en la ubicación registrada. Si lo restauras en la misma ruta, Zhaitos volverá a marcarlo como disponible.", "Aceptar");
            return;
        }

        if (it.Scan == ScanState.Removed)
        {
            owner.Ask("Escudo", "El antivirus eliminó este archivo después de descargarlo.", "Aceptar");
            return;
        }

        if (it.Status == DownloadStatus.Done && it.Scan == ScanState.Pending)
        {
            owner.Ask("Escudo", "El análisis con el antivirus de Windows sigue en curso. Espera unos segundos y vuelve a intentarlo.", "Aceptar");
            return;
        }

        if (it.Status != DownloadStatus.Done || !File.Exists(it.FilePath))
        {
            owner.Ask("Descargas", "Este archivo todavía no está listo o ya no existe en esa ubicación.", "Aceptar");
            return;
        }

        if (Shield.IsRiskyFile(it.FilePath) || it.DisguisedExecutable)
        {
            string detail = it.DisguisedExecutable ? RustFiles.Describe(RustFiles.Risk.ContentExecutable) : Shield.RiskDetail(it.FilePath);
            int r = owner.Ask("Archivo ejecutable",
                $"{it.Name}\n\nEste tipo de archivo puede ejecutar programas en tu PC. " +
                (detail.Length > 0 ? "Señales de engaño: " + detail + ". " : "") +
                (it.Scan == ScanState.Clean ? "El antivirus de Windows no encontró amenazas, pero eso no es una garantía. "
                    : it.Scan == ScanState.Unavailable ? "No se pudo analizar con el antivirus. " : "") +
                "Ábrelo solo si confías en el sitio del que lo descargaste.",
                "Mostrar en carpeta", "Abrir de todos modos");
            if (r != 1)
            {
                ShowInFolder(it);
                return;
            }
        }

        try { Process.Start(new ProcessStartInfo(it.FilePath) { UseShellExecute = true }); }
        catch (Exception ex) { Program.Log(ex); }
    }

    private static void ShowDetails(BrowserForm owner, DownloadItem? it)
    {
        if (it == null) return;
        string src = it.Source ?? "";
        int q = src.IndexOfAny(new[] { '?', '#' });
        if (q >= 0) src = src[..q] + "…";
        string scan = it.Scan switch
        {
            ScanState.Pending => "analizando…",
            ScanState.Clean => "limpio",
            ScanState.Threat => "AMENAZA (en cuarentena)",
            ScanState.Removed => "eliminado por el antivirus",
            ScanState.Unavailable => "sin analizar",
            _ => "no analizado"
        };
        string presence = it.Status == DownloadStatus.Missing ? "eliminado / no encontrado" : it.WasMissing ? "recuperado · disponible" : File.Exists(it.FilePath) ? "disponible" : "no encontrado";
        owner.Ask("Detalles de la descarga",
            $"Archivo:   {it.Name}\nOrigen:    {src}\nUbicación: {it.FilePath}\nTamaño:    {DownloadItem.Size(it.Received)}\nEstado:     {presence}\nSHA-256:   {(it.Sha256.Length > 0 ? it.Sha256 : "—")}\nAnálisis:  {scan}{(it.ScanNote.Length > 0 ? " · " + it.ScanNote : "")}",
            "Cerrar");
    }

    private static void ShowInFolder(DownloadItem? it)
    {
        if (it == null) return;
        try
        {
            if (File.Exists(it.FilePath))
            {
                Process.Start("explorer.exe", "/select,\"" + it.FilePath + "\"");
            }
            else
            {
                string? dir = Path.GetDirectoryName(it.FilePath);
                if (dir != null && Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }
}
