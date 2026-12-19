// Zhaid Browser - Buscar en la página (Ctrl+F).
// Resalta todas las coincidencias con la API de resaltado de Chromium (no modifica la página),
// muestra "n de total" y salta entre resultados con Enter / Mayús+Enter / F3.
// Solo trabaja cuando escribes o pulsas siguiente: sin temporizadores en reposo.
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal sealed class FindBar : Panel
{
    private const string Js = """
        (() => {
          const q = __Q__, step = __STEP__;
          if (!window.__zbFind) {
            const S = { q: '', r: [], i: -1, sheet: null };
            const css = () => {
              if (S.sheet) return;
              try {
                S.sheet = new CSSStyleSheet();
                S.sheet.replaceSync('::highlight(zbf){background:#D9C6D3;color:#000}::highlight(zbfc){background:#FF9632;color:#000}');
                document.adoptedStyleSheets = [...document.adoptedStyleSheets, S.sheet];
              } catch (e) {}
            };
            const paint = () => {
              if (!window.CSS || !CSS.highlights || typeof Highlight === 'undefined') return;
              CSS.highlights.delete('zbf'); CSS.highlights.delete('zbfc');
              if (!S.r.length) return;
              CSS.highlights.set('zbf', new Highlight(...S.r));
              if (S.i >= 0) CSS.highlights.set('zbfc', new Highlight(S.r[S.i]));
            };
            const collect = (needle) => {
              const out = [];
              const n = needle.toLowerCase();
              const root = document.body || document.documentElement;
              if (!root || !n) return out;
              const w = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, {
                acceptNode: (t) => {
                  const p = t.parentElement;
                  if (!p) return NodeFilter.FILTER_REJECT;
                  const g = p.tagName;
                  if (g === 'SCRIPT' || g === 'STYLE' || g === 'NOSCRIPT' || g === 'TEXTAREA') return NodeFilter.FILTER_REJECT;
                  return t.nodeValue && t.nodeValue.trim() ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT;
                }
              });
              let t;
              while ((t = w.nextNode())) {
                const s = t.nodeValue.toLowerCase();
                let k = 0;
                while ((k = s.indexOf(n, k)) >= 0) {
                  try {
                    const r = document.createRange();
                    r.setStart(t, k); r.setEnd(t, k + n.length);
                    if (r.getClientRects().length) out.push(r);
                  } catch (e) {}
                  k += n.length;
                  if (out.length >= 3000) return out;
                }
              }
              return out;
            };
            const reveal = () => {
              if (S.i < 0) return;
              const el = S.r[S.i].startContainer.parentElement;
              if (el && el.scrollIntoView) el.scrollIntoView({ block: 'center', inline: 'nearest' });
            };
            window.__zbFind = {
              run(needle, st) {
                css();
                const stale = S.r.length > 0 && !S.r[0].startContainer.isConnected;
                if (needle !== S.q || stale) { S.q = needle; S.r = collect(needle); S.i = S.r.length ? 0 : -1; }
                else if (S.r.length && st) { S.i = (S.i + st + S.r.length) % S.r.length; }
                paint(); reveal();
                return { n: S.r.length, i: S.i };
              },
              clear() {
                S.q = ''; S.r = []; S.i = -1;
                if (window.CSS && CSS.highlights) { CSS.highlights.delete('zbf'); CSS.highlights.delete('zbfc'); }
                if (S.sheet) {
                  document.adoptedStyleSheets = document.adoptedStyleSheets.filter(x => x !== S.sheet);
                  S.sheet = null;
                }
              }
            };
          }
          return window.__zbFind.run(q, step);
        })()
        """;

    private const string ClearJs = "window.__zbFind && window.__zbFind.clear()";

    private readonly Func<CoreWebView2?> _core;
    private readonly Action _focusPage;
    private readonly TextBox _box = new() { Font = Ui.Mono(10) };
    private readonly Label _count;
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 160 };
    private CoreWebView2? _last;
    private int _seq;

    public FindBar(Func<CoreWebView2?> core, Action focusPage)
    {
        _core = core;
        _focusPage = focusPage;

        Dock = DockStyle.Bottom;
        Height = Ui.S(36);
        BackColor = Ui.Panel;
        Visible = false;
        Padding = new Padding(Ui.S(6), Ui.S(4), Ui.S(6), Ui.S(4));

        _count = new Label
        {
            Dock = DockStyle.Right, Width = Ui.S(130), TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Ui.Dim, Font = Ui.Type(8, FontStyle.Bold)
        };

        Button Btn(string text, Action action)
        {
            var b = Ui.BoxButton(text, action);
            b.Dock = DockStyle.Right;
            b.Width = Ui.S(34);
            b.Margin = Padding.Empty;
            return b;
        }

        var prev = Btn("<", () => Step(-1));
        var next = Btn(">", () => Step(1));
        var close = Btn("×", CloseBar);

        _box.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _debounce.Stop();
                Step(e.Shift ? -1 : 1);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                CloseBar();
            }
        };
        _box.TextChanged += (s, e) =>
        {
            _debounce.Stop();
            _debounce.Start();
        };
        _debounce.Tick += (s, e) =>
        {
            _debounce.Stop();
            _ = Run(0);
        };

        Controls.Add(Ui.InputBox(_box));
        Controls.Add(_count);
        Controls.Add(prev);
        Controls.Add(next);
        Controls.Add(close);
    }

    public void Open()
    {
        Visible = true;
        _box.Focus();
        _box.SelectAll();
        if (_box.Text.Length > 0) _ = Run(0);
    }

    public void Step(int step) => _ = Run(step);

    public void CloseBar()
    {
        _debounce.Stop();
        Visible = false;
        _seq++;
        _count.Text = "";
        var core = _last;
        _last = null;
        if (core != null) _ = ClearOn(core);
        try { _focusPage(); } catch { }
    }

    private static async Task ClearOn(CoreWebView2 core)
    {
        try { await core.ExecuteScriptAsync(ClearJs); }
        catch { }
    }

    private async Task Run(int step)
    {
        try
        {
            var core = _core();
            if (core == null) return;
            if (_last != null && _last != core) await ClearOn(_last);
            _last = core;

            string q = _box.Text;
            if (q.Length == 0)
            {
                _seq++;
                await ClearOn(core);
                _count.Text = "";
                return;
            }

            int my = ++_seq;
            string script = Js.Replace("__Q__", JsonSerializer.Serialize(q))
                              .Replace("__STEP__", step.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string json = await core.ExecuteScriptAsync(script);
            if (my != _seq || !Visible) return;

            if (string.IsNullOrEmpty(json) || json == "null")
            {
                _count.ForeColor = Ui.Dim;
                _count.Text = "no disponible";
                return;
            }

            using var doc = JsonDocument.Parse(json);
            int n = doc.RootElement.GetProperty("n").GetInt32();
            int i = doc.RootElement.GetProperty("i").GetInt32();
            _count.ForeColor = n == 0 ? Ui.Bad : Ui.Dim;
            _count.Text = n == 0 ? "sin resultados" : $"{i + 1} de {n}";
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _debounce.Dispose();
        base.Dispose(disposing);
    }
}
