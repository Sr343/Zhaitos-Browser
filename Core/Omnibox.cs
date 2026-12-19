namespace ZhaidBrowser;

internal sealed record OmniboxSuggestion(string Title, string Url, string Kind, int Score);

internal sealed class OmniboxController : IDisposable
{
    private readonly TextBox box;
    private readonly Func<IEnumerable<OmniboxSuggestion>> source;
    private readonly Action<string> open;
    private readonly Control host;
    private readonly Panel panel;
    private readonly List<Label> rows = new();
    private OmniboxSuggestion[] current = [];
    private int selected = -1;
    private bool internalChange;
    private bool disposed;

    public OmniboxController(TextBox box, Control overlayParent, Func<IEnumerable<OmniboxSuggestion>> source, Action<string> open)
    {
        this.box = box; this.source = source; this.open = open;
        host = overlayParent;
        panel = new Panel { Visible = false, BackColor = Ui.Line, Padding = new Padding(1) };
        host.Controls.Add(panel); panel.BringToFront();
        box.TextChanged += Changed; box.KeyDown += KeyDown; box.LostFocus += LostFocus;
        box.MouseDown += (_, _) => { if (box.TextLength > 0) Refresh(); };
        host.MouseDown += HostMouseDown;
    }

    private void Changed(object? sender, EventArgs e) { if (!internalChange) Refresh(); }

    private void Refresh()
    {
        string q = box.Text.Trim();
        if (q.Length == 0) { Hide(); return; }
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var all = source().ToList();
        var managed = all.Where(x => words.All(w => (x.Title + " " + x.Url).Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => Match(x, q) + x.Score)
            .GroupBy(x => x.Url, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(7).ToArray();
        // Fase 6: ranking en Rust (shadow compara; on lo usa).
        current = managed;
        if (RustData.RankOmnibox(all, q, 7) is { } idx)
        {
            var rust = idx.Select(i => all[i]).ToArray();
            if (!rust.Select(x => x.Url).SequenceEqual(managed.Select(x => x.Url), StringComparer.Ordinal))
                RustCore.ReportMismatch("omnibox", $"csharp={managed.Length} rust={rust.Length}");
            if (RustCore.Active) current = rust;
        }
        if (current.Length == 0) current = [new OmniboxSuggestion(q, q, "search", 0)];
        selected = 0; Render();
    }

    private static int Match(OmniboxSuggestion x, string q) =>
        x.Url.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 110 :
        x.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 90 : 0;

    private void Render()
    {
        panel.SuspendLayout(); panel.Controls.Clear(); rows.Clear();
        int rowH = Ui.S(39);
        for (int i = current.Length - 1; i >= 0; i--)
        {
            int index = i; var x = current[i];
            string domain = DisplayUrl(x.Url);
            var row = new Label
            {
                Dock = DockStyle.Top, Height = rowH, Padding = new Padding(Ui.S(10), Ui.S(4), Ui.S(8), 0),
                BackColor = i == selected ? Ui.Hover : Ui.Panel, ForeColor = Ui.Fg,
                Font = Ui.Mono(8.5f), AutoEllipsis = true, Cursor = Cursors.Hand,
                Text = x.Kind == "search" ? $"Buscar: {x.Title}" : $"{CleanTitle(x.Title)}\r\n{domain}"
            };
            row.MouseEnter += (_, _) => { selected = index; PaintSelection(); };
            row.MouseDown += (_, _) => { selected = index; Accept(); };
            panel.Controls.Add(row); rows.Insert(0, row);
        }
        var pt = host.PointToClient(box.PointToScreen(new Point(0, box.Height + Ui.S(3))));
        int width = Math.Max(Ui.S(360), box.Width);
        panel.Bounds = new Rectangle(Math.Max(0, pt.X), Math.Max(0, pt.Y), Math.Min(width, host.ClientSize.Width - Math.Max(0, pt.X) - Ui.S(4)), rowH * current.Length + 2);
        panel.Visible = true; panel.BringToFront(); panel.ResumeLayout();
        box.Focus(); box.SelectionStart = box.TextLength;
    }

    private static string CleanTitle(string title) => string.IsNullOrWhiteSpace(title) ? "Página" : title.Trim();
    private static string DisplayUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var u)) return value;
        string path = u.AbsolutePath == "/" ? "" : u.AbsolutePath;
        return u.Host + path;
    }

    private void PaintSelection()
    {
        for (int i = 0; i < rows.Count; i++) rows[i].BackColor = i == selected ? Ui.Hover : Ui.Panel;
        box.Focus();
    }

    private void KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { Hide(); e.SuppressKeyPress = true; return; }
        if (!panel.Visible)
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; open(box.Text); }
            return;
        }
        if (e.KeyCode == Keys.Down) { selected = Math.Min(current.Length - 1, selected + 1); PaintSelection(); e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.Up) { selected = Math.Max(0, selected - 1); PaintSelection(); e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Accept(); }
        else if (e.KeyCode == Keys.Tab && selected >= 0 && current[selected].Kind != "search")
        {
            internalChange = true; box.Text = current[selected].Url; box.SelectionStart = box.TextLength; internalChange = false; Hide(); e.SuppressKeyPress = true;
        }
    }

    private void Accept()
    {
        if (selected < 0 || selected >= current.Length) return;
        var x = current[selected]; Hide(); open(x.Url);
    }

    private void LostFocus(object? sender, EventArgs e)
    {
        if (panel.ContainsFocus) return;
        box.BeginInvoke(new Action(() => { if (!box.Focused && !panel.ContainsFocus) Hide(); }));
    }
    private void HostMouseDown(object? sender, MouseEventArgs e) { if (!panel.Bounds.Contains(e.Location)) Hide(); }
    public void SetBrowserText(string text)
    {
        internalChange = true;
        try { box.Text = text; }
        finally { internalChange = false; }
        Hide();
    }
    public void Hide() => panel.Visible = false;
    public void Dispose() { if (disposed) return; disposed = true; panel.Dispose(); }
}
