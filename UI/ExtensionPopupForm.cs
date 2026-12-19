// Zhaitos Browser V135 - Anfitrión de interfaces de extensión.
// Sustituye al "popup de la barra" de Chrome: ventana visible, perfil "Principal", espera a que la
// interfaz se dibuje, ajusta el tamaño al contenido y, si queda vacía, muestra un diagnóstico real.
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ZhaidBrowser;

internal sealed class ExtensionPopupForm : Form
{
    private readonly CoreWebView2BrowserExtension ext;
    private readonly bool optionsOnly;
    private readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Ui.Bg };
    private readonly Panel overlay = new() { Dock = DockStyle.Fill, BackColor = Ui.Bg, Padding = new Padding(Ui.S(18)) };
    private readonly Label overlayText = new() { Dock = DockStyle.Fill, ForeColor = Ui.Fg2, BackColor = Ui.Bg, Font = Ui.Mono(9), TextAlign = ContentAlignment.TopLeft };
    private readonly FlowLayoutPanel overlayButtons = new() { Dock = DockStyle.Bottom, Height = Ui.S(46), BackColor = Ui.Bg, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
    private readonly Label footer = new() { Dock = DockStyle.Bottom, Height = Ui.S(26), BackColor = Ui.Panel, ForeColor = Ui.Dim, Font = Ui.Mono(7.8f), Padding = new Padding(Ui.S(8), 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft };
    private readonly CancellationTokenSource lifetime = new();
    private string? lastPage;

    public ExtensionProbe? Probe { get; private set; }
    public bool Rendered { get; private set; }

    private ExtensionPopupForm(CoreWebView2BrowserExtension ext, bool optionsOnly)
    {
        this.ext = ext; this.optionsOnly = optionsOnly;
        Text = ext.Name; Icon = Ui.AppIcon; BackColor = Ui.Bg; ShowInTaskbar = false; MinimizeBox = false;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(Ui.S(420), Ui.S(560)); MinimumSize = new Size(Ui.S(340), Ui.S(260));
        overlay.Controls.Add(overlayText); overlay.Controls.Add(overlayButtons);
        Controls.Add(web); Controls.Add(overlay); Controls.Add(footer);
        overlay.BringToFront();
        HandleCreated += (_, _) => Ui.DarkTitle(Handle);
        KeyPreview = true; KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
    }

    /// <summary>Abre la interfaz de la extensión junto al cursor (como el popup de Chrome).</summary>
    public static ExtensionPopupForm Open(IWin32Window? owner, CoreWebView2BrowserExtension ext, bool optionsOnly = false)
    {
        var f = new ExtensionPopupForm(ext, optionsOnly);
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        int x = Math.Max(area.Left, Math.Min(Cursor.Position.X - f.Width / 2, area.Right - f.Width));
        int y = Math.Max(area.Top, Math.Min(Cursor.Position.Y + Ui.S(12), area.Bottom - f.Height));
        f.Location = new Point(x, y);
        f.Shown += async (_, _) => await f.LoadAsync();
        if (owner != null) f.Show(owner); else f.Show();
        return f;
    }

    private void SetOverlay(string text, params (string Label, Action Run)[] buttons)
    {
        overlayText.Text = text;
        overlayButtons.Controls.Clear();
        foreach (var (label, run) in buttons)
        {
            var b = Ui.BoxButton(label, run); b.Dock = DockStyle.None; b.AutoSize = false;
            b.Size = new Size(Ui.S(Math.Max(96, label.Length * 9 + 24)), Ui.S(32)); b.Margin = new Padding(0, Ui.S(6), Ui.S(8), 0);
            overlayButtons.Controls.Add(b);
        }
        overlay.Visible = true; overlay.BringToFront();
    }

    private async Task LoadAsync()
    {
        Rendered = false;
        SetOverlay($"{ext.Name}\r\n\r\nCargando la interfaz de la extensión en el perfil Principal...");
        try
        {
            if (!ext.IsEnabled) await ext.EnableAsync(true);
            if (lifetime.IsCancellationRequested || IsDisposed) return;
            if (web.CoreWebView2 == null)
            {
                await ExtensionRuntime.AttachToMainProfileAsync(web);
                if (lifetime.IsCancellationRequested || IsDisposed || web.IsDisposed || web.CoreWebView2 == null) return;
                web.CoreWebView2.Settings.AreDevToolsEnabled = false;
                web.CoreWebView2.NewWindowRequested += OnNewWindow;
                web.CoreWebView2.WindowCloseRequested += (_, _) => { try { Close(); } catch { } };
            }

            var report = ExtensionHost.Inspect(ext);
            IReadOnlyList<string> pages = optionsOnly && !string.IsNullOrWhiteSpace(report.Options)
                ? new[] { report.Options! } : ExtensionManager.FindUiPages(ext);
            if (pages.Count == 0)
            {
                SetOverlay($"{ext.Name}\r\n\r\nLa extensión está activa pero no declara popup, opciones ni páginas de inicio.\r\n" +
                           "Si solo trabaja dentro de las páginas (content scripts), ya está funcionando en tus pestañas normales.",
                           ("CERRAR", () => Close()));
                return;
            }

            foreach (string page in pages)
            {
                if (lifetime.IsCancellationRequested || IsDisposed) return;
                lastPage = page;
                footer.Text = "Interfaz: " + page;
                if (!await NavigateAsync($"chrome-extension://{ext.Id}/{page}")) continue;
                if (await WaitForContentAsync(TimeSpan.FromSeconds(8))) { Rendered = true; break; }
            }

            Probe = await ExtensionRuntime.ProbeAsync(web.CoreWebView2, ext.Id);
            if (lifetime.IsCancellationRequested || IsDisposed) return;
            if (Rendered)
            {
                overlay.Visible = false;
                await FitToContentAsync();
                var verdict = ExtensionRuntime.Verdict(report, Probe);
                footer.Text = $"Interfaz: {lastPage} · prueba real: {ExtensionRuntime.BadgeOf(verdict.Level)}";
                if (verdict.Level == ExtensionCompatibility.Incompatible)
                    footer.ForeColor = Ui.Bad;
                return;
            }
            ShowDiagnostic(report);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            if (!IsDisposed)
                SetOverlay($"{ext.Name}\r\n\r\nNo se pudo abrir la interfaz:\r\n{ex.Message}", ("REINTENTAR", () => _ = LoadAsync()), ("CERRAR", () => Close()));
        }
    }

    private void ShowDiagnostic(ExtensionHostReport report)
    {
        var verdict = ExtensionRuntime.Verdict(report, Probe);
        string body = $"{ext.Name}\r\nRESULTADO DE LA PRUEBA REAL: {ExtensionRuntime.BadgeOf(verdict.Level)}\r\n\r\n" +
                      string.Join("\r\n", verdict.Lines) + "\r\n\r\n";
        if (report.Permissions.Contains("proxy", StringComparer.OrdinalIgnoreCase) && Probe != null && !Probe.Proxy)
            body += "QUÉ HACER\r\nEsta extensión es una VPN basada en proxy. Usa la app de escritorio del proveedor (protege todo el equipo, incluido Zhaitos) " +
                    "o configura su servidor en Menú > Red si ofrece datos de proxy/SOCKS.";
        else
            body += "QUÉ HACER\r\nPulsa REINTENTAR (algunas extensiones tardan en iniciar su service worker) o MOSTRAR IGUAL para ver la página tal cual.";
        SetOverlay(body, ("REINTENTAR", () => _ = LoadAsync()), ("MOSTRAR IGUAL", () => overlay.Visible = false), ("CERRAR", () => Close()));
    }

    private async Task<bool> NavigateAsync(string url)
    {
        if (IsDisposed || web.IsDisposed || web.CoreWebView2 == null) return false;
        var core = web.CoreWebView2;
        var done = new TaskCompletionSource<bool>();
        void Completed(object? _, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e.IsSuccess);
        core.NavigationCompleted += Completed;
        try
        {
            core.Navigate(url);
            var first = await Task.WhenAny(done.Task, Task.Delay(8000, lifetime.Token));
            return first == done.Task && await done.Task;
        }
        catch (Exception ex) { Program.Log(ex); return false; }
        finally
        {
            try { core.NavigationCompleted -= Completed; } catch { }
        }
    }

    /// <summary>La ventana ya es visible: las apps React/Vue pueden dibujar. Se sondea hasta que haya contenido.</summary>
    private async Task<bool> WaitForContentAsync(TimeSpan limit)
    {
        var end = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < end && !IsDisposed)
        {
            try
            {
                string probe = await web.CoreWebView2.ExecuteScriptAsync(
                    "(() => { const b = document.body; if (!b) return {t:0,n:0,v:0}; const r = b.getBoundingClientRect();" +
                    " return {t:(b.innerText||'').trim().length, n:b.getElementsByTagName('*').length, v:Math.round(r.width*r.height)}; })()");
                using var doc = JsonDocument.Parse(probe);
                var r = doc.RootElement;
                int t = r.GetProperty("t").GetInt32(), n = r.GetProperty("n").GetInt32();
                if (t > 0 || n > 6) return true;
            }
            catch { }
            await Task.Delay(350, lifetime.Token);
        }
        return false;
    }

    /// <summary>Imita el popup de Chrome: el tamaño se adapta al contenido (máx. 800×600).</summary>
    private async Task FitToContentAsync()
    {
        try
        {
            await Task.Delay(250, lifetime.Token);
            string json = await web.CoreWebView2.ExecuteScriptAsync(
                "(() => { const d = document.documentElement, b = document.body;" +
                " return {w: Math.max(d.scrollWidth, b ? b.scrollWidth : 0), h: Math.max(d.scrollHeight, b ? b.scrollHeight : 0)}; })()");
            using var doc = JsonDocument.Parse(json);
            int w = doc.RootElement.GetProperty("w").GetInt32(), h = doc.RootElement.GetProperty("h").GetInt32();
            if (w < 50 || h < 50) return;
            double scale = DeviceDpi / 96.0;
            int cw = (int)Math.Clamp(w * scale, Ui.S(320), Ui.S(800));
            int ch = (int)Math.Clamp(h * scale, Ui.S(200), Ui.S(600)) + footer.Height;
            ClientSize = new Size(cw, ch);
            var area = Screen.FromControl(this).WorkingArea;
            Location = new Point(Math.Max(area.Left, Math.Min(Left, area.Right - Width)), Math.Max(area.Top, Math.Min(Top, area.Bottom - Height)));
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    /// <summary>Enlaces y chrome.tabs.create de la extensión: las webs se abren como pestaña real de Zhaitos.</summary>
    private void OnNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        string uri = e.Uri ?? "";
        if (uri.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase))
        {
            e.Handled = true;
            try { web.CoreWebView2.Navigate(uri); } catch (Exception ex) { Program.Log(ex); }
            return;
        }
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
        {
            var browser = Application.OpenForms.OfType<BrowserForm>().FirstOrDefault();
            if (browser != null)
            {
                e.Handled = true;
                browser.NewTab(u.AbsoluteUri);
                browser.Activate();
            }
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { lifetime.Cancel(); lifetime.Dispose(); } catch { }
        try { web.Dispose(); } catch { }
        base.OnFormClosed(e);
    }
}
