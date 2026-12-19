// Zhaitos Browser V146.1 - Recuperar la contraseña de la cuenta con un código enviado por correo.
namespace ZhaidBrowser;

internal static class ResetPasswordDialog
{
    /// <summary>Devuelve el correo usado si la contraseña se cambió (sesión iniciada); null si se canceló.</summary>
    public static string? Show(IWin32Window owner, string email)
    {
        using var f = Ui.DarkForm("Recuperar contraseña", Ui.S(500), Ui.S(470));
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false;
        f.MinimizeBox = false;
        string? result = null;
        bool busy = false;

        var header = Ui.DialogHeader("Recuperar contraseña");
        var help = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(58), BackColor = Ui.Bg, ForeColor = Ui.Fg2, Font = Ui.Mono(9),
            Padding = new Padding(Ui.S(16), Ui.S(10), Ui.S(16), Ui.S(4)),
            Text = "1. Escribe tu correo y pulsa ENVIAR CÓDIGO.\n2. Copia el código del correo y elige una contraseña nueva."
        };
        var status = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(40), BackColor = Ui.Panel, ForeColor = Ui.Dim, Font = Ui.Mono(9),
            Padding = new Padding(Ui.S(16), Ui.S(4), Ui.S(16), Ui.S(4)), TextAlign = ContentAlignment.MiddleLeft
        };
        Ui.BottomLine(status);

        var emailBox = new TextBox { Font = Ui.Mono(10), Text = (email ?? "").Trim() };
        var codeBox = new TextBox { Font = Ui.Mono(12), MaxLength = 10 };
        var pass1 = new TextBox { Font = Ui.Mono(10), UseSystemPasswordChar = true };
        var pass2 = new TextBox { Font = Ui.Mono(10), UseSystemPasswordChar = true };
        codeBox.KeyPress += (s, e) => { if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true; };

        Panel Field(string label, Control box)
        {
            var p = new Panel { Dock = DockStyle.Top, Height = Ui.S(56), BackColor = Ui.Bg, Padding = new Padding(Ui.S(16), Ui.S(4), Ui.S(16), Ui.S(4)) };
            p.Controls.Add(box);
            p.Controls.Add(new Label { Text = label, Dock = DockStyle.Top, Height = Ui.S(20), ForeColor = Ui.Dim, Font = Ui.Mono(9) });
            return p;
        }

        void SetStatus(string text, Color color)
        {
            if (f.IsDisposed) return;
            void Apply() { if (!f.IsDisposed) { status.Text = text; status.ForeColor = color; } }
            if (f.InvokeRequired) f.BeginInvoke(Apply); else Apply();
        }

        Button? btnSend = null, btnChange = null;
        var cooldown = new System.Windows.Forms.Timer { Interval = 1000 };
        void RefreshUi()
        {
            if (f.IsDisposed) return;
            int left = SupabaseSync.ResetCooldownLeft;
            if (btnSend != null)
            {
                btnSend.Enabled = !busy && left == 0;
                btnSend.Text = left > 0 ? $"REENVIAR ({left})" : "ENVIAR CÓDIGO";
            }
            if (btnChange != null) btnChange.Enabled = !busy;
            emailBox.Enabled = codeBox.Enabled = pass1.Enabled = pass2.Enabled = !busy;
            cooldown.Enabled = left > 0;
        }
        cooldown.Tick += (s, e) => RefreshUi();
        f.FormClosed += (s, e) => { cooldown.Stop(); cooldown.Dispose(); };

        async Task RunBusyAsync(Func<Task> work)
        {
            if (busy) return;
            busy = true; RefreshUi();
            try { await work(); }
            catch (Exception ex) { Program.Log(ex); SetStatus("Error de conexión: " + ex.Message, Ui.Bad); }
            finally { busy = false; RefreshUi(); }
        }

        btnSend = Ui.DialogButton("Enviar código", () => _ = RunBusyAsync(async () =>
        {
            SetStatus("Enviando código…", Ui.Fg2);
            var (ok, msg) = await SupabaseSync.RequestPasswordResetAsync(emailBox.Text);
            SetStatus(msg, ok ? Ui.Good : Ui.Bad);
            if (ok) codeBox.Focus();
        }));

        btnChange = Ui.DialogButton("Cambiar contraseña", () => _ = RunBusyAsync(async () =>
        {
            if (pass1.Text != pass2.Text) { SetStatus("Las dos contraseñas no coinciden.", Ui.Bad); return; }
            SetStatus("Comprobando código…", Ui.Fg2);
            var (ok, msg) = await SupabaseSync.ResetPasswordWithCodeAsync(emailBox.Text, codeBox.Text, pass1.Text);
            SetStatus(msg, ok ? Ui.Good : Ui.Bad);
            if (ok)
            {
                pass1.Text = pass2.Text = codeBox.Text = "";
                result = emailBox.Text.Trim();
                await Task.Delay(900);
                if (!f.IsDisposed) f.Close();
            }
        }), primary: true);

        var sendRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Ui.S(44), BackColor = Ui.Bg, Padding = new Padding(Ui.S(12), Ui.S(4), Ui.S(16), 0), WrapContents = false };
        sendRow.Controls.Add(btnSend);

        var bottom = Ui.ButtonRow(rightToLeft: true);
        var cancel = Ui.DialogButton("Cancelar", () => f.Close());
        bottom.Controls.Add(btnChange);
        bottom.Controls.Add(cancel);
        f.CancelButton = cancel;

        f.Controls.Add(Field("Repite la contraseña nueva", Ui.InputBox(pass2)));
        f.Controls.Add(Field("Contraseña nueva (mínimo 8 caracteres)", Ui.InputBox(pass1)));
        f.Controls.Add(Field("Código recibido por correo", Ui.InputBox(codeBox)));
        f.Controls.Add(sendRow);
        f.Controls.Add(Field("Correo de la cuenta", Ui.InputBox(emailBox)));
        f.Controls.Add(status);
        f.Controls.Add(help);
        f.Controls.Add(header);
        f.Controls.Add(bottom);

        SetStatus("El código caduca en poco tiempo; úsalo en cuanto llegue.", Ui.Dim);
        RefreshUi();
        f.Shown += (s, e) => (string.IsNullOrWhiteSpace(emailBox.Text) ? emailBox : (Control)btnSend!).Focus();
        f.ShowDialog(owner);
        return result;
    }
}
