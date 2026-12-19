using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Text.Json;

namespace ZhaidBrowser;

internal sealed class ExtensionManagerForm : Form
{
    private readonly Panel host = new() { Dock = DockStyle.Fill, BackColor = Ui.Bg, Padding = new Padding(Ui.S(16)) };
    private readonly Label title = new() { Dock = DockStyle.Top, Height = Ui.S(42), ForeColor = Ui.Fg, Font = Ui.Type(13, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = Ui.S(30), ForeColor = Ui.Dim, BackColor = Ui.Panel, Font = Ui.Mono(8.5f), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(Ui.S(10), 0, 0, 0) };
    private AddonCatalog catalog = new();
    private string catalogSource = "";
    private readonly bool openProton;

    public ExtensionManagerForm(bool openProton = false)
    {
        this.openProton = openProton;
        Text = "Zhaitos · Add-ons"; Icon = Ui.AppIcon; StartPosition = FormStartPosition.CenterParent;
        Width = Ui.S(980); Height = Ui.S(680); MinimumSize = new Size(Ui.S(760), Ui.S(520)); BackColor = Ui.Bg;
        var root = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };
        var nav = BuildNav();
        var content = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg, Padding = new Padding(Ui.S(8), 0, 0, 0) };
        content.Controls.Add(host); content.Controls.Add(title); content.Controls.Add(status);
        root.Controls.Add(content); root.Controls.Add(nav); Controls.Add(root);
        Shown += async (_, _) =>
        {
            Ui.DarkTitle(Handle);
            try
            {
                await ExtensionRuntime.EnsureProfileAsync(this);
                if (IsDisposed) return;
                await LoadCatalog();
                if (IsDisposed) return;
                if (this.openProton) ShowProton(); else ShowDiscover();
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                if (!IsDisposed) status.Text = "No se pudo inicializar el perfil de extensiones: " + ex.Message;
            }
        };
    }

    private Panel BuildNav()
    {
        var nav = new Panel { Dock = DockStyle.Left, Width = Ui.S(190), BackColor = Ui.Panel, Padding = new Padding(Ui.S(10)) };
        var brand = new Label { Dock = DockStyle.Top, Height = Ui.S(70), Text = "ZHAITOS\r\nADD-ONS", ForeColor = Ui.Accent, Font = Ui.Type(13, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
        nav.Controls.Add(NavButton("DIAGNÓSTICO", ShowDiagnostics));
        nav.Controls.Add(NavButton("CÓMO INSTALAR", ShowHelp));
        nav.Controls.Add(NavButton("INSTALAR MANUAL", ShowManual));
        nav.Controls.Add(NavButton("PROTON VPN", ShowProton));
        nav.Controls.Add(NavButton("INSTALADAS", ShowInstalled));
        nav.Controls.Add(NavButton("DESCUBRIR", ShowDiscover));
        nav.Controls.Add(brand);
        return nav;
    }

    private Button NavButton(string text, Action action)
    {
        var b = new Button { Dock = DockStyle.Top, Height = Ui.S(42), Text = text, FlatStyle = FlatStyle.Flat, BackColor = Ui.Panel, ForeColor = Ui.Fg2, Font = Ui.Type(8.5f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0; b.FlatAppearance.MouseOverBackColor = Ui.Hover; b.Click += (_, _) => action(); return b;
    }

    private void BeginPage(string heading)
    {
        title.Text = heading.ToUpperInvariant(); host.Controls.Clear(); status.Text = "";
    }

    private async Task LoadCatalog()
    {
        status.Text = "Cargando catálogo...";
        try { var result = await AddonCatalogService.LoadAsync(); catalog = result.Catalog; catalogSource = result.Source; status.Text = $"{catalogSource} · {catalog.Extensions.Count} extensión(es)"; }
        catch (Exception ex) { catalog = new(); catalogSource = "Error"; status.Text = "No se pudo cargar el catálogo: " + ex.Message; }
    }

    private void ShowDiscover()
    {
        BeginPage("Descubrir extensiones");
        var page = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };
        var search = DarkInput("Buscar extensiones de Chrome..."); search.Dock = DockStyle.Top; search.Height = Ui.S(36);
        var cards = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Ui.Bg, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, Ui.S(8), 0, 0) };
        var engine = new WebView2 { Size = new Size(1,1), Location = new Point(-10,-10), Visible = true }; // V137: visible (1px) para que su handle exista y el motor no se quede esperando
        page.Controls.Add(cards); page.Controls.Add(search); page.Controls.Add(engine); host.Controls.Add(page);
        bool searching=false;
        async Task Run()
        {
            string q=search.Text.Trim(); if(q.Length<2){status.Text="Escribe al menos 2 caracteres.";return;}
            cards.Controls.Clear(); cards.Controls.Add(EmptyCard("Buscando en Chrome Web Store...")); status.Text="Obteniendo resultados renderizados...";
            if(searching){status.Text="Ya hay una búsqueda en curso...";return;}
            searching=true; search.Enabled=false;
            try { var stage=new Progress<string>(t=>{if(!IsDisposed)status.Text=t;}); var rows=await ChromeExtensionProvider.SearchAsync(engine,q,stage); cards.Controls.Clear(); if(rows.Count==0) cards.Controls.Add(EmptyCard("No se encontraron resultados. Prueba otra palabra, o pega aquí el enlace o el ID de la extensión de Chrome Web Store.")); foreach(var x in rows) cards.Controls.Add(ChromeCard(x)); status.Text=$"{rows.Count} resultado(s) · tarjetas Zhaitos"; }
            catch(TimeoutException){cards.Controls.Clear();cards.Controls.Add(EmptyCard("Chrome Web Store tardó demasiado en responder. Pulsa Enter para reintentar, o pega el enlace o el ID de la extensión para instalarla directamente."));status.Text="Tiempo de espera agotado · la búsqueda se canceló";}
            catch(Exception ex){cards.Controls.Clear();cards.Controls.Add(EmptyCard("No se pudo buscar: "+ex.Message+"\r\nPuedes pegar el enlace o el ID de la extensión."));status.Text="Error de búsqueda";}
            finally{searching=false; if(!search.IsDisposed){search.Enabled=true; search.Focus();}}
        }
        search.KeyDown += (_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;_=Run();}};
        cards.Controls.Add(EmptyCard("Busca y pulsa Enter, o pega el enlace / ID de una extensión de Chrome Web Store para instalarla directamente."));
        status.Text="Chrome Web Store como fuente · interfaz y gestión Zhaitos";
    }

    private Control ChromeCard(ChromeExtensionResult x)
    {
        var card=Card(Ui.S(140));
        var name=LabelText(x.Name,11,Ui.Fg,FontStyle.Bold);name.Location=new Point(Ui.S(14),Ui.S(12));name.Size=new Size(Ui.S(560),Ui.S(26));
        var id=LabelText("CHROME · "+x.Id,8,Ui.Dim);id.Location=new Point(Ui.S(14),Ui.S(40));id.Size=new Size(Ui.S(500),Ui.S(20));
        var desc=LabelText(x.Description,8.5f,Ui.Fg2);desc.Location=new Point(Ui.S(14),Ui.S(66));desc.Size=new Size(Ui.S(590),Ui.S(55));desc.AutoEllipsis=true;
        var install=CardButton("INSTALAR",()=>_=InstallChrome(x));install.Location=new Point(Ui.S(630),Ui.S(28));install.Size=new Size(Ui.S(140),Ui.S(34));
        var view=CardButton("VER FICHA",()=>{try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(x.StoreUrl){UseShellExecute=true});}catch(Exception ex){status.Text=ex.Message;}});view.Location=new Point(Ui.S(630),Ui.S(72));view.Size=new Size(Ui.S(140),Ui.S(34));
        card.Controls.AddRange([name,id,desc,install,view]);return card;
    }

    private async Task InstallChrome(ChromeExtensionResult x)
    {
        if(MessageBox.Show(this,$"{x.Name}\r\n\r\nZhaitos descargará el paquete CRX de Chromium, validará su estructura y manifest.json, mostrará sus permisos después de extraerlo y lo registrará en el perfil.\r\n\r\n¿Continuar?","Instalar extensión",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
        UseWaitCursor=true;
        try{var progress=new Progress<int>(p=>status.Text=$"Instalando {x.Name} · {p}%");var ext=await ChromeExtensionProvider.InstallAsync(x,progress);status.Text="Instalada: "+ext.Name;MessageBox.Show(this,"Extensión instalada en el perfil de Zhaitos. Reinicia la pestaña o el navegador si la extensión lo requiere.","Zhaitos Add-ons",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        catch(Exception ex){status.Text="No se pudo instalar: "+ex.Message;MessageBox.Show(this,ex.Message,"Instalación bloqueada",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        finally{UseWaitCursor=false;}
    }

    private Control AddonCard(AddonEntry addon)
    {
        var card = Card(Ui.S(132));
        var name = LabelText(addon.Name, 11, Ui.Fg, FontStyle.Bold); name.Location = new Point(Ui.S(14), Ui.S(12)); name.Size = new Size(Ui.S(500), Ui.S(25));
        var publisher = LabelText($"{addon.Publisher} · v{addon.Version}", 8.5f, Ui.Dim); publisher.Location = new Point(Ui.S(14), Ui.S(38)); publisher.Size = new Size(Ui.S(500), Ui.S(22));
        var desc = LabelText(addon.Description, 9, Ui.Fg2); desc.Location = new Point(Ui.S(14), Ui.S(65)); desc.Size = new Size(Ui.S(620), Ui.S(45)); desc.AutoEllipsis = true;
        string badgeText = addon.Verified ? "VERIFICADA" : addon.Compatibility.ToUpperInvariant();
        var badge = LabelText(badgeText, 8, addon.Verified ? Ui.Good : Ui.Accent, FontStyle.Bold); badge.Anchor = AnchorStyles.Top | AnchorStyles.Right; badge.TextAlign = ContentAlignment.MiddleRight; badge.Location = new Point(Ui.S(650), Ui.S(15)); badge.Size = new Size(Ui.S(110), Ui.S(22));
        bool ready = !string.IsNullOrWhiteSpace(addon.PackageUrl) && !string.IsNullOrWhiteSpace(addon.Sha256) && addon.Size > 0;
        var install = CardButton(ready ? "INSTALAR" : "PRÓXIMAMENTE", () => { if (ready) _ = InstallCatalog(addon); }); install.Anchor = AnchorStyles.Bottom | AnchorStyles.Right; install.Location = new Point(Ui.S(630), Ui.S(78)); install.Size = new Size(Ui.S(140), Ui.S(34)); install.Enabled = ready;
        card.Controls.AddRange([name, publisher, desc, badge, install]); return card;
    }

    private async Task InstallCatalog(AddonEntry addon)
    {
        string permissions = string.Join("\r\n", addon.Permissions.Concat(addon.HostPermissions).Select(x => "• " + ExtensionValidator.Explain(x)));
        if (MessageBox.Show(this, $"{addon.Name} · {addon.Publisher}\r\n\r\nPermisos solicitados:\r\n{permissions}\r\n\r\nZhaitos comprobará HTTPS, tamaño, SHA-256, rutas y manifest.json.\r\n\r\n¿Instalar?", "Confirmar extensión", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        UseWaitCursor = true; status.Text = "Preparando descarga...";
        try
        {
            var progress = new Progress<int>(p => status.Text = $"Instalando {addon.Name} · {p}%");
            var ext = await AddonCatalogService.InstallAsync(addon, progress);
            status.Text = $"Instalada correctamente: {ext.Name}";
        }
        catch (Exception ex) { status.Text = "No se pudo instalar: " + ex.Message; }
        finally { UseWaitCursor = false; }
    }

    private async void ShowInstalled()
    {
        BeginPage("Extensiones instaladas"); var page = ScrollPage(); host.Controls.Add(page);
        try
        {
            var all = await ExtensionManager.ListAsync();
            if (all.Count == 0) page.Controls.Add(EmptyCard("Todavía no hay extensiones instaladas."));
            foreach (var ext in all) page.Controls.Add(InstalledCard(ext));
            status.Text = $"{all.Count} extensión(es) registradas en el perfil de Zhaitos";
        }
        catch (Exception ex) { page.Controls.Add(EmptyCard(ex.Message)); }
    }

    private Control InstalledCard(CoreWebView2BrowserExtension ext)
    {
        var report = ExtensionHost.Inspect(ext);
        var live = ExtensionRuntime.LastProbe(ext.Id);
        var verdict = ExtensionRuntime.Verdict(report, live);
        var level = live != null ? verdict.Level : report.Compatibility;
        string badge = live != null ? "PRUEBA REAL: " + ExtensionRuntime.BadgeOf(level) : "ESTÁTICO: " + report.Badge;
        var card = Card(Ui.S(112));
        var name = LabelText(ext.Name, 10.5f, Ui.Fg, FontStyle.Bold); name.Location = new Point(Ui.S(14), Ui.S(14)); name.Size = new Size(Ui.S(370), Ui.S(26)); name.AutoEllipsis = true;
        var state = LabelText((ext.IsEnabled ? "ACTIVA" : "DESACTIVADA") + " · " + badge, 8, level == ExtensionCompatibility.Incompatible ? Ui.Bad : level == ExtensionCompatibility.Compatible ? Ui.Good : Ui.Accent, FontStyle.Bold); state.Location = new Point(Ui.S(14), Ui.S(44)); state.Size = new Size(Ui.S(370), Ui.S(22)); state.AutoEllipsis = true;
        var summary = LabelText($"V{report.Version} · Manifest V{report.ManifestVersion} · permisos {report.Permissions.Length} · hosts {report.HostPermissions.Length}", 7.8f, Ui.Dim); summary.Location = new Point(Ui.S(14), Ui.S(70)); summary.Size = new Size(Ui.S(370), Ui.S(22)); summary.AutoEllipsis = true;
        var open = CardButton("ABRIR", () => _ = OpenExtension(ext, false)); open.Location = new Point(Ui.S(394), Ui.S(40)); open.Size = new Size(Ui.S(80), Ui.S(32));
        var options = CardButton("OPCIONES", () => _ = OpenExtension(ext, true)); options.Location = new Point(Ui.S(482), Ui.S(40)); options.Size = new Size(Ui.S(90), Ui.S(32)); options.Enabled = !string.IsNullOrWhiteSpace(report.Options);
        var details = CardButton("DETALLES", () => ShowExtensionDetails(report)); details.Location = new Point(Ui.S(580), Ui.S(40)); details.Size = new Size(Ui.S(90), Ui.S(32));
        var toggle = CardButton(ext.IsEnabled ? "OFF" : "ON", async () => { try { await ext.EnableAsync(!ext.IsEnabled); ShowInstalled(); } catch (Exception ex) { status.Text = ex.Message; } }); toggle.Location = new Point(Ui.S(678), Ui.S(40)); toggle.Size = new Size(Ui.S(50), Ui.S(32));
        var remove = CardButton("X", async () => { try { string id = ext.Id; await ext.RemoveAsync(); ExtensionRuntime.Forget(id); ShowInstalled(); } catch (Exception ex) { status.Text = ex.Message; } }); remove.Location = new Point(Ui.S(736), Ui.S(40)); remove.Size = new Size(Ui.S(40), Ui.S(32));
        card.Controls.AddRange([name, state, summary, open, options, details, toggle, remove]); return card;
    }

    private void ShowExtensionDetails(ExtensionHostReport report)
    {
        using var f = Ui.DarkForm("Detalles · " + report.Name, Ui.S(760), Ui.S(680));
        var live = ExtensionRuntime.LastProbe(report.Id);
        var verdict = ExtensionRuntime.Verdict(report, live);
        string liveText = live == null ? "\r\n\r\nPRUEBA REAL\r\nTodavía no se ha probado. Pulsa ABRIR para ejecutarla."
            : $"\r\n\r\nPRUEBA REAL · {ExtensionRuntime.BadgeOf(verdict.Level)} · {live.When:dd/MM/yyyy HH:mm}\r\n" + string.Join("\r\n", verdict.Lines) +
              $"\r\n\r\nAPIS EXPUESTAS POR EL MOTOR\r\nruntime {(live.RuntimeId.Length > 0 ? "sí" : "no")} · storage {(live.Storage ? "sí" : "no")} · tabs {(live.Tabs ? "sí" : "no")} · proxy {(live.Proxy ? "sí" : "no")} · webRequest {(live.WebRequest ? "sí" : "no")} · onAuthRequired {(live.AuthRequired ? "sí" : "no")} · DNR {(live.DeclarativeNetRequest ? "sí" : "no")} · scripting {(live.Scripting ? "sí" : "no")} · service worker {live.Worker}";
        var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Ui.Bg, ForeColor = Ui.Fg2, BorderStyle = BorderStyle.None, Font = Ui.Mono(9), Text = ExtensionHost.Details(report) + liveText };
        f.Controls.Add(box); f.ShowDialog(this);
    }

    private async Task OpenExtension(CoreWebView2BrowserExtension ext, bool optionsOnly)
    {
        // V135: ventana visible en el perfil "Principal" (antes se abría en el perfil por defecto, donde la
        // extensión no existe, y se comprobaba con la ventana aún oculta: por eso la interfaz salía vacía).
        try
        {
            var popup = ExtensionPopupForm.Open(this, ext, optionsOnly);
            status.Text = "Abriendo interfaz de " + ext.Name + "...";
            popup.FormClosed += (_, _) =>
            {
                if (IsDisposed) return;
                status.Text = popup.Rendered ? "Interfaz cerrada · resultado guardado en DETALLES" : "La interfaz no se dibujó · revisa DETALLES";
                if (title.Text == "EXTENSIONES INSTALADAS") ShowInstalled();
                else if (title.Text == "PROTON VPN") ShowProton();
            };
            await Task.CompletedTask;
        }
        catch (Exception ex) { status.Text = "No se pudo abrir la interfaz de la extensión: " + ex.Message; }
    }

    private async void ShowProton()
    {
        BeginPage("Proton VPN"); var page = ScrollPage(); host.Controls.Add(page);
        try
        {
            var proton = await ExtensionManager.FindProtonAsync();
            var info = Card(Ui.S(230));
            if (proton == null)
            {
                var text = LabelText("PROTON VPN\r\n\r\nNo está instalada en el perfil actual. Busca Proton VPN en DESCUBRIR e instálala desde Zhaitos Add-ons.", 9.5f, Ui.Fg2);
                text.TextAlign = ContentAlignment.TopLeft;
                text.Location = new Point(Ui.S(16), Ui.S(16)); text.Size = new Size(Ui.S(720), Ui.S(100)); info.Controls.Add(text); status.Text = "Proton VPN no instalada";
            }
            else
            {
                var report = ExtensionHost.Inspect(proton);
                var live = ExtensionRuntime.LastProbe(proton.Id);
                var verdict = ExtensionRuntime.Verdict(report, live);
                string result = live == null ? "Prueba real: pendiente (pulsa ABRIR / ADMINISTRAR)." : "Prueba real: " + ExtensionRuntime.BadgeOf(verdict.Level) + "\r\n" + string.Join("\r\n", verdict.Lines.Take(4));
                var text = LabelText($"PROTON VPN\r\n\r\nPerfil: {ExtensionRuntime.MainProfile} · ID: {proton.Id}\r\nEstado: {(proton.IsEnabled ? "ACTIVA" : "DESACTIVADA")}\r\n{result}", 9.5f, live != null && verdict.Level == ExtensionCompatibility.Incompatible ? Ui.Bad : Ui.Fg2);
                text.TextAlign = ContentAlignment.TopLeft;
                text.Location = new Point(Ui.S(16), Ui.S(16)); text.Size = new Size(Ui.S(740), Ui.S(146));
                var open = CardButton("ABRIR / ADMINISTRAR", () => _ = OpenExtension(proton, false)); open.Location = new Point(Ui.S(16), Ui.S(178)); open.Size = new Size(Ui.S(210), Ui.S(34));
                var toggle = CardButton(proton.IsEnabled ? "DESACTIVAR" : "ACTIVAR", async () => { await proton.EnableAsync(!proton.IsEnabled); ShowProton(); }); toggle.Location = new Point(Ui.S(238), Ui.S(178)); toggle.Size = new Size(Ui.S(150), Ui.S(34));
                info.Controls.AddRange([text, open, toggle]); status.Text = "Proton VPN detectada y administrable";
            }
            page.Controls.Add(info);
        }
        catch (Exception ex) { page.Controls.Add(EmptyCard(ex.Message)); status.Text = "Error al detectar Proton VPN"; }
    }

    private void ShowManual()
    {
        BeginPage("Instalación avanzada"); var page = ScrollPage(); host.Controls.Add(page);
        var c = Card(Ui.S(180)); var text = LabelText("INSTALAR DESDE CARPETA\r\n\r\nOpción reservada para desarrollo, extensiones privadas o pruebas. Selecciona la carpeta final que contiene manifest.json y JavaScript ya compilado.", 9.5f, Ui.Fg2); text.TextAlign = ContentAlignment.TopLeft; text.Location = new Point(Ui.S(16), Ui.S(16)); text.Size = new Size(Ui.S(710), Ui.S(100));
        var b = CardButton("SELECCIONAR CARPETA", () => _ = ManualInstall()); b.Location = new Point(Ui.S(16), Ui.S(125)); b.Size = new Size(Ui.S(220), Ui.S(34)); c.Controls.AddRange([text, b]); page.Controls.Add(c);
    }

    private async Task ManualInstall()
    {
        using var d = new FolderBrowserDialog { Description = "Selecciona la carpeta que contiene manifest.json", UseDescriptionForTitle = true }; if (d.ShowDialog(this) != DialogResult.OK) return;
        try { var m = ExtensionValidator.Validate(d.SelectedPath); string perms = string.Join("\r\n", m.Permissions.Concat(m.HostPermissions).Select(x => "• " + ExtensionValidator.Explain(x))); if (MessageBox.Show(this, $"{m.Name} {m.Version}\r\n\r\n{perms}\r\n\r\n¿Instalar?", "Revisar permisos", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return; var x = await ExtensionManager.InstallAsync(d.SelectedPath); status.Text = "Instalada: " + x.Name; }
        catch (Exception ex) { status.Text = "No se pudo instalar: " + ex.Message; }
    }

    private void ShowHelp()
    {
        BeginPage("Cómo instalar"); var page = ScrollPage(); host.Controls.Add(page);
        AddHelp(page, "01 · INSTALACIÓN NORMAL", "Abre Descubrir y busca directamente en la página oficial de Chrome Web Store cargada dentro de Zhaitos Add-ons. Ya no se intenta interpretar el HTML de resultados.");
        AddHelp(page, "02 · CATÁLOGO ZHAITOS", "El catálogo integrado queda como control interno para integraciones administradas, bloqueos y compatibilidad especial; ya no es la fuente principal del buscador. La búsqueda normal usa Chrome Web Store.");
        AddHelp(page, "03 · INSTALACIÓN MANUAL", "Usa Instalar manual solamente para desarrollo o extensiones privadas. La carpeta seleccionada debe contener manifest.json y JavaScript compilado, normalmente dentro de dist, build, distribution o release.");
        AddHelp(page, "04 · SEGURIDAD", "Revisa especialmente permisos como proxy, webRequest, scripting y acceso a todos los sitios. Una actualización que solicite permisos adicionales debe volver a confirmarse.");
        AddHelp(page, "05 · COMPATIBILIDAD", "Zhaitos admite Manifest V3. Al pulsar ABRIR se ejecuta una prueba real que consulta qué APIs chrome.* expone el motor y la guarda en DETALLES. Bloqueadores, gestores de contraseñas y herramientas de página suelen funcionar; las VPN basadas en chrome.proxy dependen de que el motor exponga esa API.");
    }

    private void ShowDiagnostics()
    {
        BeginPage("Diagnóstico"); var page = ScrollPage(); host.Controls.Add(page);
        var c = Card(Ui.S(170)); var result = LabelText("Pulsa Ejecutar diagnóstico.", 9.5f, Ui.Fg2); result.TextAlign = ContentAlignment.TopLeft; result.Location = new Point(Ui.S(16), Ui.S(16)); result.Size = new Size(Ui.S(720), Ui.S(85));
        var b = CardButton("EJECUTAR DIAGNÓSTICO", async () => { try { var xs = await ExtensionManager.ListAsync(); result.Text = $"PERFIL WEBVIEW2 · {ExtensionRuntime.MainProfile} · OK\r\nEXTENSIONES · {xs.Count} · PROBADAS EN VIVO · {xs.Count(x => ExtensionRuntime.LastProbe(x.Id) != null)}\r\nCATÁLOGO · {catalogSource}\r\nPROTON COMPILADA · {(File.Exists(Path.Combine(AppContext.BaseDirectory, "ManagedExtensions", "ProtonVPN", "manifest.json")) ? "SÍ" : "NO")}"; } catch (Exception ex) { result.Text = "ERROR · " + ex.Message; } }); b.Location = new Point(Ui.S(16), Ui.S(110)); b.Size = new Size(Ui.S(230), Ui.S(34)); c.Controls.AddRange([result, b]); page.Controls.Add(c);
    }

    private static FlowLayoutPanel ScrollPage() => new() { Dock = DockStyle.Fill, BackColor = Ui.Bg, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, Ui.S(4), 0, Ui.S(10)) };
    private static Panel Card(int height)
    {
        var p = new Panel { Width = Ui.S(790), Height = height, BackColor = Ui.Cell, Margin = new Padding(0, 0, 0, Ui.S(10)), Padding = new Padding(Ui.S(1)) };
        p.Paint += (_, e) => { using var pen = new Pen(Ui.Line); e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1); };
        return p;
    }
    private static Label LabelText(string text, float size, Color color, FontStyle style = FontStyle.Regular) => new() { Text = text, ForeColor = color, BackColor = Ui.Cell, Font = Ui.Type(size, style), TextAlign = ContentAlignment.MiddleLeft };
    private static Button CardButton(string text, Action action)
    {
        var b = Ui.BoxButton(text, action);
        b.Dock = DockStyle.None;
        b.AutoSize = false;
        b.Margin = Padding.Empty;
        b.BackColor = Ui.Panel;
        b.FlatAppearance.BorderColor = Ui.Line;
        b.FlatAppearance.BorderSize = 1;
        b.TextAlign = ContentAlignment.MiddleCenter;
        return b;
    }
    private static TextBox DarkInput(string placeholder) { var t = new TextBox { PlaceholderText = placeholder, BackColor = Ui.Cell, ForeColor = Ui.Fg, BorderStyle = BorderStyle.FixedSingle, Font = Ui.Mono(10), Margin = new Padding(0, 0, 0, Ui.S(6)) }; return t; }
    private static Button SmallButton(string text, Action action) { var b = CardButton(text, action); b.AutoSize = true; b.Height = Ui.S(30); b.Margin = new Padding(0, Ui.S(5), Ui.S(6), 0); return b; }
    private static Control EmptyCard(string message) { var c = Card(Ui.S(100)); var l = LabelText(message, 9.5f, Ui.Dim); l.TextAlign = ContentAlignment.TopLeft; l.Dock = DockStyle.Fill; l.Padding = new Padding(Ui.S(16)); c.Controls.Add(l); return c; }
    private static void AddHelp(FlowLayoutPanel page, string heading, string body) { var c = Card(Ui.S(130)); var h = LabelText(heading, 10, Ui.Accent, FontStyle.Bold); h.Location = new Point(Ui.S(16), Ui.S(14)); h.Size = new Size(Ui.S(720), Ui.S(24)); var b = LabelText(body, 9, Ui.Fg2); b.TextAlign = ContentAlignment.TopLeft; b.Location = new Point(Ui.S(16), Ui.S(45)); b.Size = new Size(Ui.S(720), Ui.S(70)); c.Controls.AddRange([h, b]); page.Controls.Add(c); }
}
