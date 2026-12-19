// Zhaid Browser - Vista flotante que sigue al cursor mientras arrastras una pestaña.
namespace ZhaidBrowser;

internal sealed class TabGhost : Form
{
    private readonly Label _hint;

    public TabGhost(string title)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Ui.Accent;
        Opacity = 0.92;
        Size = new Size(Ui.S(270), Ui.S(48));
        Padding = new Padding(1);

        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Panel, Padding = new Padding(Ui.S(8), Ui.S(5), Ui.S(8), Ui.S(4)) };
        var name = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(19), Text = title, ForeColor = Ui.Fg,
            Font = Ui.Mono(9, FontStyle.Bold), AutoEllipsis = true
        };
        _hint = new Label { Dock = DockStyle.Fill, ForeColor = Ui.Accent, Font = Ui.Type(7.5f, FontStyle.Bold) };
        inner.Controls.Add(_hint);
        inner.Controls.Add(name);
        Controls.Add(inner);


    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80; // layered, transparente al ratón, sin foco, sin barra de tareas
            return cp;
        }
    }

    public void MoveTo(Point cursor, string hint)
    {
        Location = new Point(cursor.X + Ui.S(16), cursor.Y + Ui.S(14));
        _hint.Text = hint.ToUpperInvariant();
        if (!Visible) Show();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
    }
}
