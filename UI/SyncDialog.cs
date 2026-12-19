// Zhaitos Browser - Ventana de cuenta y sincronización en la nube (Supabase)
namespace ZhaidBrowser;

internal static class SyncDialog
{
    public static void Show(IWin32Window owner, Func<List<Item>>? getCurrentTabs = null, Action? onDataUpdated = null)
    {
        using var f = Ui.DarkForm("Cuenta y sincronización", Ui.S(560), Ui.S(524));
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false;

        var header = Ui.DialogHeader("Cuenta y sincronización (Supabase)");

        var info = new Label
        {
            Dock = DockStyle.Top,
            Height = Ui.S(64),
            Padding = new Padding(Ui.S(16), Ui.S(10), Ui.S(16), Ui.S(4)),
            ForeColor = Ui.Fg2,
            BackColor = Ui.Bg,
            Font = Ui.Mono(9)
        };

        var status = new Label
        {
            Dock = DockStyle.Top,
            Height = Ui.S(32),
            Padding = new Padding(Ui.S(16), Ui.S(4), Ui.S(16), Ui.S(4)),
            ForeColor = Ui.Dim,
            BackColor = Ui.Panel,
            Font = Ui.Mono(9),
            TextAlign = ContentAlignment.MiddleLeft
        };
        Ui.BottomLine(status);

        var emailBox = new TextBox { Font = Ui.Mono(10), Text = SupabaseSync.Email };
        var passBox = new TextBox { UseSystemPasswordChar = true, Font = Ui.Mono(10) };
        var nameBox = new TextBox { Font = Ui.Mono(10) };

        Panel Field(string label, TextBox box)
        {
            var p = new Panel
            {
                Dock = DockStyle.Top,
                Height = Ui.S(58),
                BackColor = Ui.Bg,
                Padding = new Padding(Ui.S(16), Ui.S(4), Ui.S(16), Ui.S(4))
            };
            var l = new Label
            {
                Text = label,
                Dock = DockStyle.Top,
                Height = Ui.S(20),
                ForeColor = Ui.Dim,
                Font = Ui.Mono(9)
            };
            p.Controls.Add(Ui.InputBox(box));
            p.Controls.Add(l);
            return p;
        }

        var actionsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = Ui.S(54),
            BackColor = Ui.Bg,
            Padding = new Padding(Ui.S(16), Ui.S(8), Ui.S(16), Ui.S(4)),
            WrapContents = false
        };

        Label? lnkForgot = null;
        Button? btnSignIn = null;
        Button? btnSignUp = null;
        Button? btnSync = null;
        Button? btnSignOut = null;
        bool busy = false;

        void SetStatus(string text, Color color)
        {
            if (f.IsDisposed) return;
            void Apply()
            {
                if (f.IsDisposed) return;
                status.Text = text;
                status.ForeColor = color;
            }
            if (f.InvokeRequired) f.BeginInvoke(Apply);
            else Apply();
        }

        void RefreshUi()
        {
            bool signed = SupabaseSync.IsSignedIn;
            string last = string.IsNullOrEmpty(SupabaseSync.LastSyncUtc)
                ? "nunca"
                : (DateTimeOffset.TryParse(SupabaseSync.LastSyncUtc, out var dto)
                    ? dto.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")
                    : SupabaseSync.LastSyncUtc);

            info.Text = signed
                ? $"Sesión activa: {SupabaseSync.Email}\nEquipo: {Environment.MachineName} · Última sincronización: {last}"
                : $"No has iniciado sesión.\nServidor: {SupabaseSync.DefaultUrl}";

            emailBox.Enabled = !busy && !signed;
            passBox.Enabled = !busy && !signed;
            nameBox.Enabled = !busy && !signed;

            if (lnkForgot != null) { lnkForgot.Visible = !signed; lnkForgot.Enabled = !busy; }
            if (btnSignIn != null) { btnSignIn.Visible = !signed; btnSignIn.Enabled = !busy && !signed; }
            if (btnSignUp != null) { btnSignUp.Visible = !signed; btnSignUp.Enabled = !busy && !signed; }
            if (btnSync != null) { btnSync.Visible = signed; btnSync.Enabled = !busy && signed; }
            if (btnSignOut != null) { btnSignOut.Visible = signed; btnSignOut.Enabled = !busy && signed; }
        }

        void OnSyncStatus(string msg) => SetStatus(msg, Ui.Fg2);
        SupabaseSync.StatusChanged += OnSyncStatus;
        f.FormClosed += (s, e) => SupabaseSync.StatusChanged -= OnSyncStatus;

        async Task RunBusyAsync(Func<Task> work)
        {
            if (busy) return;
            busy = true;
            RefreshUi();
            try { await work(); }
            catch (Exception ex)
            {
                Program.Log(ex);
                SetStatus("Error: " + ex.Message, Ui.Bad);
            }
            finally
            {
                busy = false;
                if (!f.IsDisposed) RefreshUi();
            }
        }

        btnSignIn = Ui.DialogButton("Iniciar sesión", () => _ = RunBusyAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(emailBox.Text) || string.IsNullOrEmpty(passBox.Text))
            {
                SetStatus("Escribe tu correo y contraseña.", Ui.Bad);
                return;
            }
            SetStatus("Iniciando sesión…", Ui.Fg2);
            var (ok, msg) = await SupabaseSync.SignInAsync(emailBox.Text, passBox.Text);
            SetStatus(msg, ok ? Ui.Good : Ui.Bad);
            if (ok)
            {
                passBox.Text = "";
                var report = await SupabaseSync.SyncAllAsync(getCurrentTabs?.Invoke());
                SetStatus(report.Message, report.Ok ? Ui.Good : Ui.Bad);
                if (report.Ok) onDataUpdated?.Invoke();
            }
        }), primary: true);

        btnSignUp = Ui.DialogButton("Crear cuenta", () => _ = RunBusyAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(emailBox.Text) || passBox.Text.Length < 6)
            {
                SetStatus("Usa un correo válido y una contraseña de al menos 6 caracteres.", Ui.Bad);
                return;
            }
            SetStatus("Creando cuenta…", Ui.Fg2);
            var (ok, msg) = await SupabaseSync.SignUpAsync(emailBox.Text, passBox.Text, nameBox.Text);
            SetStatus(msg, ok ? Ui.Good : Ui.Bad);
            if (ok && SupabaseSync.IsSignedIn)
            {
                passBox.Text = "";
                await SupabaseSync.EnsureDeviceAsync();
                var report = await SupabaseSync.SyncAllAsync(getCurrentTabs?.Invoke());
                SetStatus(report.Message, report.Ok ? Ui.Good : Ui.Bad);
                if (report.Ok) onDataUpdated?.Invoke();
            }
        }));

        btnSync = Ui.DialogButton("Sincronizar ahora", () => _ = RunBusyAsync(async () =>
        {
            var report = await SupabaseSync.SyncAllAsync(getCurrentTabs?.Invoke());
            string detail = report.Ok
                ? $"OK · fav:{report.FavoritesSynced} hist:{report.HistorySynced} tabs:{report.TabsSynced} zoom:{report.ZoomSynced} reglas:{report.RulesSynced}"
                : report.Message;
            SetStatus(detail, report.Ok ? Ui.Good : Ui.Bad);
            if (report.Ok) onDataUpdated?.Invoke();
        }), primary: true);

        btnSignOut = Ui.DialogButton("Cerrar sesión", () => _ = RunBusyAsync(async () =>
        {
            await SupabaseSync.SignOutAsync();
            SetStatus("Sesión cerrada.", Ui.Dim);
        }));

        lnkForgot = Ui.Link("¿Olvidaste tu contraseña?", () =>
        {
            if (busy) return;
            if (ResetPasswordDialog.Show(f, emailBox.Text) is { } usedEmail)
            {
                emailBox.Text = usedEmail;
                passBox.Text = "";
                SetStatus("Contraseña cambiada. Sincronizando…", Ui.Good);
                RefreshUi();
                _ = RunBusyAsync(async () =>
                {
                    var report = await SupabaseSync.SyncAllAsync(getCurrentTabs?.Invoke());
                    SetStatus(report.Message, report.Ok ? Ui.Good : Ui.Bad);
                    if (report.Ok) onDataUpdated?.Invoke();
                });
            }
        }, Ui.Mono(8.5f), Ui.Fg2, new Padding(0));
        var forgotRow = new Panel { Dock = DockStyle.Top, Height = Ui.S(22), BackColor = Ui.Bg, Padding = new Padding(Ui.S(16), 0, Ui.S(16), 0) };
        lnkForgot.Dock = DockStyle.Right;
        forgotRow.Controls.Add(lnkForgot);

        actionsPanel.Controls.Add(btnSignIn);
        actionsPanel.Controls.Add(btnSignUp);
        actionsPanel.Controls.Add(btnSync);
        actionsPanel.Controls.Add(btnSignOut);

        var note = new Label
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(Ui.S(16), Ui.S(10), Ui.S(16), Ui.S(6)),
            ForeColor = Ui.Dim,
            BackColor = Ui.Bg,
            Font = Ui.Mono(8.5f),
            Text = "Sincroniza: ajustes, favoritos, historial, pestañas abiertas, zoom por sitio, reglas de detección y Biblioteca.\nLa bóveda de contraseñas permanece local (DPAPI) y solo se sube cifrada en el cliente si lo activas."
        };

        var bottomRow = Ui.ButtonRow(rightToLeft: true);
        var closeBtn = Ui.DialogButton("Cerrar", () => f.Close());
        bottomRow.Controls.Add(closeBtn);
        f.CancelButton = closeBtn;

        f.Controls.Add(note);
        f.Controls.Add(actionsPanel);
        f.Controls.Add(forgotRow);
        f.Controls.Add(Field("Nombre visible (opcional al crear cuenta)", nameBox));
        f.Controls.Add(Field("Contraseña", passBox));
        f.Controls.Add(Field("Correo electrónico", emailBox));
        f.Controls.Add(info);
        f.Controls.Add(status);
        f.Controls.Add(header);
        f.Controls.Add(bottomRow);

        SetStatus(SupabaseSync.IsSignedIn ? "Listo para sincronizar." : "Desconectado.", Ui.Dim);
        RefreshUi();
        f.Shown += (s, e) => (SupabaseSync.IsSignedIn ? (Control)btnSync : emailBox).Focus();
        f.ShowDialog(owner);
    }
}
