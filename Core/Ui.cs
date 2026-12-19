// Zhaitos Browser - Sistema visual: colores, tipografía, escalado DPI y controles reutilizables
using System.Runtime.InteropServices;

namespace ZhaidBrowser;

internal static class Ui
{
    public static readonly float K;

    static Ui()
    {
        try
        {
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            K = g.DpiX / 96f;
        }
        catch
        {
            K = 1f;
        }
        if (K < 1f) K = 1f;
    }

    /// <summary>Escala píxeles de diseño (96 DPI) al DPI real de la pantalla.</summary>
    public static int S(int v) => (int)Math.Round(v * K);

    // ───────────── Paleta: negro predominante + acento lavanda ─────────────
    public static readonly Color Bg = Color.FromArgb(0, 0, 0);
    public static readonly Color Panel = Color.FromArgb(10, 10, 10);
    public static readonly Color Cell = Color.FromArgb(20, 20, 20);
    public static readonly Color Hover = Color.FromArgb(36, 36, 36);
    public static readonly Color Line = Color.FromArgb(54, 54, 54);
    public static readonly Color Fg = Color.FromArgb(236, 236, 236);
    public static readonly Color Fg2 = Color.FromArgb(185, 185, 185);
    public static readonly Color Dim = Color.FromArgb(125, 125, 125);
    public static readonly Color Accent = Color.FromArgb(217, 198, 211);
    public static readonly Color AccentDark = Color.FromArgb(188, 166, 182);
    public static readonly Color Good = Color.FromArgb(110, 220, 140);
    public static readonly Color Bad = Color.FromArgb(240, 100, 100);
    public static readonly Color PrivateFrame = Color.FromArgb(120, 80, 160);

    public static Font Mono(float size, FontStyle style = FontStyle.Regular) => new("Consolas", size, style);
    public static Font Type(float size, FontStyle style = FontStyle.Regular) => new("Courier New", size, style);

    public static string Spaced(string s) => string.Join(" ", s.ToCharArray());

    // ───────────── Integración con Windows (modo oscuro) ─────────────
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string pszSubAppName, string? pszSubIdList);

    public static void DarkTitle(IntPtr handle)
    {
        int on = 1;
        try { DwmSetWindowAttribute(handle, 20, ref on, sizeof(int)); } catch { }
    }

    /// <summary>Barras de desplazamiento oscuras (Windows 10 1809+).</summary>
    public static void DarkScroll(Control c)
    {
        void Apply()
        {
            try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { }
        }

        if (c.IsHandleCreated) Apply();
        else c.HandleCreated += (s, e) => Apply();
    }

    private static Icon? _appIcon;

    /// <summary>Icono de Zhaitos Browser (varios tamaños incrustados). Se carga una sola vez.</summary>
    public static Icon AppIcon
    {
        get
        {
            if (_appIcon != null) return _appIcon;
            try
            {
                using var s = typeof(Ui).Assembly.GetManifestResourceStream("zhaid.ico");
                if (s != null) _appIcon = new Icon(s);
            }
            catch
            {
            }
            return _appIcon ??= SystemIcons.Application;
        }
    }

    public static void Run(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            Program.Log(ex);
            MessageBox.Show(ex.Message, "Zhaitos Browser");
        }
    }

    public static void BottomLine(Control c) =>
        c.Paint += (s, e) =>
        {
            using var pen = new Pen(Line);
            e.Graphics.DrawLine(pen, 0, c.Height - 1, c.Width, c.Height - 1);
        };

    // ───────────── Controles ─────────────

    /// <summary>Botón en caja, estilo máquina de escribir.</summary>
    public static Button BoxButton(string text, Action action)
    {
        var b = new Button
        {
            Text = text, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Cell, ForeColor = Fg,
            Font = Type(7.5f, FontStyle.Bold), Margin = new Padding(S(1)), Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false, TextAlign = ContentAlignment.MiddleCenter
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);
        b.FlatAppearance.MouseOverBackColor = Hover;
        b.FlatAppearance.MouseDownBackColor = AccentDark;
        b.Click += (s, e) => Run(action);
        return b;
    }

    /// <summary>Botón para diálogos (tamaño automático).</summary>
    public static Button DialogButton(string text, Action action, bool primary = false)
    {
        var b = new Button
        {
            Text = text.ToUpperInvariant(), AutoSize = true, MinimumSize = new Size(S(90), S(32)),
            FlatStyle = FlatStyle.Flat, BackColor = primary ? Accent : Cell, ForeColor = primary ? Color.Black : Fg,
            Font = Type(9, FontStyle.Bold), Margin = new Padding(S(4), 0, 0, 0), Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false, Padding = new Padding(S(8), 0, S(8), 0)
        };
        b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(120, 120, 120);
        b.FlatAppearance.MouseOverBackColor = primary ? AccentDark : Hover;
        b.Click += (s, e) => Run(action);
        return b;
    }

    /// <summary>Enlace de texto en mayúsculas (navegación inferior y acciones).</summary>
    public static Label Link(string text, Action action, Font font, Color color, Padding margin)
    {
        var l = new Label
        {
            Text = text, AutoSize = true, Font = font, ForeColor = color, Tag = color, Cursor = Cursors.Hand,
            Margin = margin, BackColor = Bg
        };
        l.MouseEnter += (s, e) => l.ForeColor = Accent;
        l.MouseLeave += (s, e) => l.ForeColor = l.Tag is Color c ? c : Fg;
        l.Click += (s, e) => Run(action);
        return l;
    }

    public static void SetLinkColor(Label l, Color c)
    {
        l.Tag = c;
        l.ForeColor = c;
    }

    /// <summary>Sección con cabecera pequeña en mayúsculas y línea separadora.</summary>
    public static Panel Section(string title, Control content, DockStyle dock, int height, out Label header)
    {
        var p = new Panel
        {
            Dock = dock, BackColor = Line,
            Padding = dock switch
            {
                DockStyle.Top => new Padding(0, 0, 0, 1),
                DockStyle.Bottom => new Padding(0, 1, 0, 0),
                _ => Padding.Empty
            }
        };
        if (height > 0) p.Height = height;

        header = new Label
        {
            Text = title.ToUpperInvariant(), Dock = DockStyle.Top, Height = S(18), Font = Type(7.5f, FontStyle.Bold),
            ForeColor = Dim, BackColor = Panel, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(6), 0, 0, 0)
        };
        BottomLine(header);

        content.Dock = DockStyle.Fill;
        p.Controls.Add(content);
        p.Controls.Add(header);
        return p;
    }

    /// <summary>Caja de texto con marco fino.</summary>
    public static Panel InputBox(TextBox box)
    {
        box.BorderStyle = BorderStyle.None;
        box.BackColor = Cell;
        box.ForeColor = Fg;
        box.Dock = DockStyle.Fill;

        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Cell, Padding = new Padding(S(6), S(3), S(6), 0) };
        inner.Controls.Add(box);
        var outer = new Panel { Dock = DockStyle.Fill, BackColor = Line, Padding = new Padding(1) };
        outer.Controls.Add(inner);
        return outer;
    }

    public static ContextMenuStrip Menu() => new()
    {
        Renderer = new DarkMenuRenderer(),
        BackColor = Panel, ForeColor = Fg, Font = Mono(9.5f), ShowImageMargin = false, ShowCheckMargin = true
    };

    public static ToolStripMenuItem MenuItem(string text, Action action, bool isChecked = false)
    {
        var item = new ToolStripMenuItem(text) { ForeColor = Fg, Checked = isChecked };
        item.Click += (s, e) => Run(action);
        return item;
    }

    public static ListBox DarkList()
    {
        var l = new ListBox
        {
            Dock = DockStyle.Fill, BackColor = Panel, ForeColor = Fg, BorderStyle = BorderStyle.None,
            Font = Mono(10), IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(26)
        };
        l.DrawItem += (s, e) =>
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using var b = new SolidBrush(sel ? Accent : (e.Index % 2 == 0 ? Panel : Color.FromArgb(16, 16, 16)));
            e.Graphics.FillRectangle(b, e.Bounds);
            var r = new Rectangle(e.Bounds.X + S(10), e.Bounds.Y, e.Bounds.Width - S(12), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, l.Items[e.Index]?.ToString() ?? "", l.Font, r,
                sel ? Color.Black : Fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        DarkScroll(l);
        return l;
    }

    public static Form DarkForm(string title, int width, int height)
    {
        var f = new Form
        {
            Text = title, Width = width, Height = height, StartPosition = FormStartPosition.CenterParent,
            BackColor = Bg, ForeColor = Fg, Font = Mono(10), MinimizeBox = false, ShowInTaskbar = false, Icon = AppIcon
        };
        f.HandleCreated += (s, e) => DarkTitle(f.Handle);
        return f;
    }

    public static Label DialogHeader(string title)
    {
        var l = new Label
        {
            Dock = DockStyle.Top, Height = S(28), Text = Spaced(title.ToUpperInvariant()),
            Font = Type(8.5f, FontStyle.Bold), ForeColor = Dim, BackColor = Panel,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(12), 0, 0, 0)
        };
        BottomLine(l);
        return l;
    }

    public static FlowLayoutPanel ButtonRow(bool rightToLeft = false) => new()
    {
        Dock = DockStyle.Bottom, Height = S(52), BackColor = Bg, Padding = new Padding(S(12), S(8), S(12), S(8)),
        WrapContents = false, FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
    };
}

/// <summary>V88 · Renderizador oscuro de menús: la flecha de "hay más opciones" se dibuja en color claro.</summary>
internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = false; }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item != null && !e.Item.Enabled ? Ui.Dim : Ui.Fg;
        base.OnRenderArrow(e);
    }
}

internal sealed class DarkColors : ProfessionalColorTable
{
    public override Color MenuItemSelected => Ui.Hover;
    public override Color MenuItemSelectedGradientBegin => Ui.Hover;
    public override Color MenuItemSelectedGradientEnd => Ui.Hover;
    public override Color MenuItemPressedGradientBegin => Ui.Cell;
    public override Color MenuItemPressedGradientEnd => Ui.Cell;
    public override Color MenuItemBorder => Ui.Line;
    public override Color MenuBorder => Ui.Line;
    public override Color ToolStripDropDownBackground => Ui.Panel;
    public override Color ImageMarginGradientBegin => Ui.Panel;
    public override Color ImageMarginGradientMiddle => Ui.Panel;
    public override Color ImageMarginGradientEnd => Ui.Panel;
    public override Color SeparatorDark => Ui.Line;
    public override Color SeparatorLight => Ui.Line;
    public override Color CheckBackground => Ui.AccentDark;
    public override Color CheckSelectedBackground => Ui.Accent;
    public override Color CheckPressedBackground => Ui.Accent;
}
