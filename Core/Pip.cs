// Zhaid Browser - Picture-in-Picture: sacar el video de la página a una ventana flotante siempre encima.
// Tres formas de usarlo: botón flotante sobre el video (como Firefox), botón PIP de la barra / Ctrl+Alt+P,
// y la opción "Sacar video" del clic derecho sobre un video.
using System.Text.Json;

namespace ZhaidBrowser;

internal static class Pip
{
    /// <summary>Resultado de pedir PiP desde el navegador.</summary>
    internal enum Outcome { Opened, Closed, NoVideo, Unsupported, Failed }

    /// <summary>
    /// Expresión que ejecuta el navegador (vía DevTools, con gesto de usuario) en la página principal.
    /// hostActive indica si el navegador sabe que ya hay un PiP abierto desde esta pestaña.
    /// </summary>
    internal static string Call(bool hostActive, double x = -1, double y = -1) =>
        "window.__zbTogglePip ? window.__zbTogglePip(null, " + (hostActive ? "true" : "false") + ", " +
        x.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", " +
        y.ToString(System.Globalization.CultureInfo.InvariantCulture) + ") : 'no-script'";

    /// <summary>Convierte la respuesta de Runtime.evaluate en un resultado y un detalle.</summary>
    internal static (Outcome Outcome, string Detail) Parse(string cdpJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(cdpJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("exceptionDetails", out var ex))
            {
                string text = ex.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                return (Outcome.Failed, text);
            }
            string val = root.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v)
                ? v.GetString() ?? "" : "";
            return val switch
            {
                "ok" => (Outcome.Opened, ""),
                "exit" => (Outcome.Closed, ""),
                "no-video" => (Outcome.NoVideo, ""),
                "unsupported" or "no-script" => (Outcome.Unsupported, val),
                _ => (Outcome.Failed, val.StartsWith("error:", StringComparison.Ordinal) ? val[6..].Trim() : val)
            };
        }
        catch (Exception ex)
        {
            return (Outcome.Failed, ex.Message);
        }
    }

    /// <summary>Se inyecta en todas las páginas y en todos los iframes.</summary>
    internal const string Script = """
        (() => {
          if (window.__zbPip) return;
          window.__zbPip = true;

          const post = (on) => {
            try { window.chrome.webview.postMessage({ kind: 'zb-pip', on: on }); } catch (e) {}
          };

          /* ── Búsqueda de videos (incluye componentes con shadow DOM) ── */
          const allVideos = () => {
            const out = [];
            const walk = (root) => {
              let nodes;
              try { nodes = root.querySelectorAll('*'); } catch (e) { return; }
              for (const el of nodes) {
                if (el.tagName === 'VIDEO') out.push(el);
                if (el.shadowRoot) walk(el.shadowRoot);
              }
            };
            walk(document);
            return out;
          };

          const usable = (v) => v && v.readyState > 0 && v.videoWidth > 0 && v.clientWidth > 0 && v.clientHeight > 0;

          const pickVideo = () => {
            let best = null, bestScore = -1;
            for (const v of allVideos()) {
              if (!usable(v)) continue;
              const r = v.getBoundingClientRect();
              const visW = Math.max(0, Math.min(r.right, innerWidth) - Math.max(r.left, 0));
              const visH = Math.max(0, Math.min(r.bottom, innerHeight) - Math.max(r.top, 0));
              const score = (v.paused || v.ended ? 0 : 1e9) + visW * visH;
              if (score > bestScore) { best = v; bestScore = score; }
            }
            return best;
          };

          const videoAt = (x, y, root) => {
            root = root || document;
            let els;
            try { els = root.elementsFromPoint(x, y); } catch (e) { return null; }
            for (const el of els) {
              if (el.tagName === 'VIDEO') return el;
              if (el.shadowRoot) { const v = videoAt(x, y, el.shadowRoot); if (v) return v; }
            }
            return null;
          };

          /* ── Aviso al navegador de que hay (o ya no hay) un PiP abierto ── */
          const watch = (v) => {
            if (!v || v.__zbPipWatch) return;
            v.__zbPipWatch = true;
            v.addEventListener('enterpictureinpicture', () => post(true));
            v.addEventListener('leavepictureinpicture', () => post(false));
          };
          document.addEventListener('enterpictureinpicture', () => post(true), true);
          document.addEventListener('leavepictureinpicture', () => post(false), true);

          /* ── Cerrar un PiP que está en un iframe hijo ── */
          const relayExit = () => {
            for (let i = 0; i < window.frames.length; i++) {
              try { window.frames[i].postMessage({ __zbPipExit: 1 }, '*'); } catch (e) {}
            }
          };
          window.addEventListener('message', (e) => {
            if (!e.data || e.data.__zbPipExit !== 1) return;
            if (document.pictureInPictureElement) document.exitPictureInPicture().catch(() => {});
            relayExit();
          }, true);

          /* ── Abrir / cerrar ── */
          window.__zbTogglePip = async (v, hostActive, x, y) => {
            try {
              if (!document.pictureInPictureEnabled) return 'unsupported';
              if (document.pictureInPictureElement) { await document.exitPictureInPicture(); return 'exit'; }
              if (hostActive) { relayExit(); return 'exit'; }
              if (!v && typeof x === 'number' && x >= 0) v = videoAt(x, y);
              if (!usable(v)) v = pickVideo();
              if (!v) return 'no-video';
              watch(v);
              v.disablePictureInPicture = false;
              v.removeAttribute('disablepictureinpicture');
              await v.requestPictureInPicture();
              return 'ok';
            } catch (e) {
              return 'error: ' + (e && e.name ? e.name + ' ' : '') + (e && e.message ? e.message : '');
            }
          };

          /* ── Botón flotante sobre el video (como Firefox) ── */
          if (!document.pictureInPictureEnabled) return;

          let btn = null, hideTimer = 0, last = 0;
          const ensureBtn = () => {
            if (btn) return btn;
            btn = document.createElement('div');
            btn.textContent = '\u29C9 SACAR VIDEO';
            btn.setAttribute('role', 'button');
            btn.style.cssText = 'position:fixed;z-index:2147483647;display:none;padding:6px 10px;' +
              'background:#D9C6D3;color:#000;font:700 11px Consolas,"Segoe UI",monospace;letter-spacing:.5px;' +
              'border:1px solid #000;cursor:pointer;box-shadow:0 2px 8px rgba(0,0,0,.6);user-select:none;' +
              'pointer-events:auto;line-height:1.2';
            const stop = (e) => { e.stopPropagation(); };
            btn.addEventListener('mousedown', stop, true);
            btn.addEventListener('mouseup', stop, true);
            btn.addEventListener('click', (e) => {
              e.preventDefault(); e.stopPropagation();
              window.__zbTogglePip(btn.__video, false, -1, -1);
              btn.style.display = 'none';
            }, true);
            btn.addEventListener('mouseenter', () => clearTimeout(hideTimer));
            (document.documentElement || document.body).appendChild(btn);
            return btn;
          };

          document.addEventListener('mousemove', (e) => {
            const now = Date.now();
            if (now - last < 150) return;
            last = now;
            if (document.fullscreenElement) return;
            const v = videoAt(e.clientX, e.clientY);
            if (!usable(v) || v.clientWidth < 220 || v.clientHeight < 120) return;
            if (v === document.pictureInPictureElement) return;
            const r = v.getBoundingClientRect();
            const b = ensureBtn();
            b.__video = v;
            b.style.left = Math.max(Math.min(r.right - 130, innerWidth - 140), 4) + 'px';
            b.style.top = Math.max(r.top + 10, 4) + 'px';
            b.style.display = 'block';
            clearTimeout(hideTimer);
            hideTimer = setTimeout(() => { if (btn) btn.style.display = 'none'; }, 2500);
          }, true);
        })();
        """;
}
