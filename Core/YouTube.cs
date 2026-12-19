// Zhaid Browser - Bloqueo de anuncios de YouTube.
// YouTube sirve los anuncios desde su propio dominio, así que no se pueden cortar solo por dominio. Se combinan tres capas:
//   1) Limpieza de los datos que describen los anuncios (reproductor, inicio, búsqueda, Shorts) antes de que YouTube los use.
//   2) Ocultar los huecos y avisos de anuncios en la página.
//   3) Si aun así se reproduce un anuncio: silenciarlo, acelerarlo, saltarlo y devolver el volumen y la velocidad.
// También quita el aviso de "bloqueadores de anuncios" y bloquea las peticiones de anuncios y seguimiento de YouTube.
using System.Text.Json;

namespace ZhaidBrowser;

internal static class YouTube
{
    private const string HostCheck = @"/(^|\.)youtube(-nocookie)?\.com$/.test(location.hostname)";

    public static bool IsYouTubeHost(string? host) =>
        !string.IsNullOrEmpty(host) &&
        (host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
         host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) ||
         host.Equals("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase) ||
         host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>Peticiones de anuncios y seguimiento de anuncios que YouTube hace a su propio dominio.</summary>
    public static bool IsAdRequest(Uri u)
    {
        if (!IsYouTubeHost(u.Host)) return false;
        string p = u.AbsolutePath;
        return p.StartsWith("/pagead/", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("/api/stats/ads", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("/ptracking", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("/get_midroll_info", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("/youtubei/v1/player/ad_break", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Contador que envía la propia página (anuncios eliminados u omitidos).</summary>
    public static bool TryCount(string json, string source)
    {
        if (!json.Contains("\"zb-yt\"", StringComparison.Ordinal)) return false;
        if (!Uri.TryCreate(source, UriKind.Absolute, out var u) || !IsYouTubeHost(u.Host)) return true;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("n", out var n) && n.TryGetInt32(out int count))
                Shared.YtAds += Math.Clamp(count, 0, 50);
        }
        catch
        {
        }
        return true;
    }

    public static string Script() => Js.Replace("__HOSTCHECK__", HostCheck);

    private const string Js = """
        (() => {
          if (!__HOSTCHECK__) return;
          if (window.__zbYt) return;
          window.__zbYt = true;

          /* ── Contador hacia el navegador ── */
          let pend = 0, timer = 0;
          const count = (n) => {
            pend += n || 1;
            if (timer) return;
            timer = setTimeout(() => {
              const k = pend; pend = 0; timer = 0;
              try { window.chrome.webview.postMessage({ kind: 'zb-yt', n: k }); } catch (e) {}
            }, 2000);
          };

          /* ── 1) Limpiar los datos de anuncios ── */
          const AD_PROPS = ['adPlacements', 'playerAds', 'adSlots', 'adBreakHeartbeatParams'];
          const AD_ITEMS = ['adSlotRenderer', 'promotedSponsoredContentRenderer', 'displayAdRenderer', 'inFeedAdLayoutRenderer'];
          const MARK = /"(?:adPlacements|playerAds|adSlots|adSlotRenderer|promotedSponsoredContentRenderer|displayAdRenderer|inFeedAdLayoutRenderer)"/;

          const isAdItem = (x) => {
            if (!x || typeof x !== 'object') return false;
            for (const k of AD_ITEMS) if (k in x) return true;
            const inner = (x.richItemRenderer && x.richItemRenderer.content) || (x.richSectionRenderer && x.richSectionRenderer.content);
            if (inner && typeof inner === 'object') for (const k of AD_ITEMS) if (k in inner) return true;
            return false;
          };

          const prune = (o, depth) => {
            depth = depth || 0;
            if (!o || typeof o !== 'object' || depth > 40) return o;
            if (Array.isArray(o)) {
              for (let i = o.length - 1; i >= 0; i--) {
                if (isAdItem(o[i])) { o.splice(i, 1); count(1); } else prune(o[i], depth + 1);
              }
              return o;
            }
            for (const k of AD_PROPS) {
              if (k in o) { try { delete o[k]; } catch (e) { try { o[k] = undefined; } catch (x) {} } count(1); }
            }
            for (const k of Object.keys(o)) prune(o[k], depth + 1);
            return o;
          };

          const origParse = JSON.parse;
          JSON.parse = function (text) {
            const r = origParse.apply(this, arguments);
            try { if (typeof text === 'string' && text.length > 200 && MARK.test(text)) prune(r); } catch (e) {}
            return r;
          };

          const trap = (name) => {
            let val;
            try {
              Object.defineProperty(window, name, {
                configurable: true, enumerable: true,
                get: () => val,
                set: (v) => { try { prune(v); } catch (e) {} val = v; }
              });
            } catch (e) {}
          };
          trap('ytInitialPlayerResponse');
          trap('ytInitialData');

          const API = /\/youtubei\/v1\/(player|next|browse|search|get_watch|reel\/reel_watch_sequence|reel\/reel_item_watch)/;
          const origFetch = window.fetch;
          if (origFetch) {
            window.fetch = function (input) {
              const p = origFetch.apply(this, arguments);
              let url = '';
              try { url = typeof input === 'string' ? input : (input && input.url) || String(input); } catch (e) {}
              if (!API.test(url)) return p;
              return p.then(resp => {
                try {
                  return resp.clone().text().then(text => {
                    if (!MARK.test(text)) return resp;
                    const obj = origParse(text);
                    prune(obj);
                    return new Response(JSON.stringify(obj), { status: resp.status, statusText: resp.statusText, headers: resp.headers });
                  }, () => resp);
                } catch (e) { return resp; }
              });
            };
          }

          /* ── 2) Ocultar huecos y avisos ── */
          const HIDE = [
            '#masthead-ad', '#player-ads', 'ytd-ad-slot-renderer', 'ytd-in-feed-ad-layout-renderer', 'ytd-display-ad-renderer',
            'ytd-promoted-sparkles-web-renderer', 'ytd-promoted-video-renderer', 'ytd-banner-promo-renderer',
            'ytd-statement-banner-renderer', 'ytd-companion-slot-renderer', 'ytd-action-companion-ad-renderer',
            'ytd-player-legacy-desktop-watch-ads-renderer', 'yt-mealbar-promo-renderer', 'ytm-promoted-sparkles-web-renderer',
            'ytm-companion-ad-renderer', '.ytp-ad-overlay-container', '.ytp-ad-overlay-slot', '.ytp-ad-image-overlay',
            'ytd-rich-item-renderer:has(> #content > ytd-ad-slot-renderer)', 'ytd-rich-section-renderer:has(ytd-statement-banner-renderer)',
            'tp-yt-paper-dialog:has(ytd-enforcement-message-view-model)', 'ytd-enforcement-message-view-model'
          ].join(',') + '{display:none!important}';
          const addCss = () => {
            try { const s = new CSSStyleSheet(); s.replaceSync(HIDE); document.adoptedStyleSheets = [...document.adoptedStyleSheets, s]; }
            catch (e) { try { const st = document.createElement('style'); st.textContent = HIDE; (document.head || document.documentElement).appendChild(st); } catch (x) {} }
          };
          if (document.documentElement) addCss(); else document.addEventListener('DOMContentLoaded', addCss);

          /* ── 3) Si se cuela un anuncio: silenciar, acelerar, saltar y restaurar ── */
          const SKIP = '.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-ad-skip-button-container button, .ytp-skip-ad button';
          const AD_UI = '.ytp-ad-player-overlay, .ytp-ad-text, .ytp-ad-preview-container, .ytp-ad-persistent-progress-bar-container, .ytp-ad-simple-ad-badge, .ytp-ad-skip-button-container, .ytp-ad-badge';
          let savedRate = 1, savedMuted = false, inAd = false;

          const safePlay = (v) => { try { const pr = v.play(); if (pr && pr.catch) pr.catch(() => {}); } catch (x) {} };

          const clearEnforcement = (video) => {
            const e = document.querySelector('ytd-enforcement-message-view-model');
            if (!e) return;
            const dlg = e.closest('tp-yt-paper-dialog') || e;
            try { dlg.remove(); } catch (x) {}
            document.querySelectorAll('tp-yt-iron-overlay-backdrop').forEach(b => { try { b.remove(); } catch (x) {} });
            try { document.documentElement.style.overflow = ''; document.body.style.overflow = ''; } catch (x) {}
            if (video && video.paused) safePlay(video);
            count(1);
          };

          const tick = () => {
            const player = document.querySelector('.html5-video-player');
            const video = player ? (player.querySelector('video.html5-main-video') || player.querySelector('video')) : null;

            document.querySelectorAll('.ytp-ad-overlay-close-button').forEach(b => { try { b.click(); } catch (x) {} });
            clearEnforcement(video);
            if (!player || !video) return;

            const ad = player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting');
            if (!ad) {
              if (inAd) {
                inAd = false;
                try { video.muted = savedMuted; video.playbackRate = savedRate; } catch (x) {}
              } else {
                if (video.playbackRate > 0 && video.playbackRate <= 4) savedRate = video.playbackRate;
                savedMuted = video.muted;
              }
              return;
            }

            if (!inAd) { inAd = true; count(1); }
            try { video.muted = true; video.playbackRate = 16; } catch (x) {}
            player.querySelectorAll(SKIP).forEach(b => { try { b.click(); } catch (x) {} });
            const d = video.duration;
            if (isFinite(d) && d > 0 && d <= 180 && player.querySelector(AD_UI) && video.currentTime < d - 0.2) {
              try { video.currentTime = d - 0.05; } catch (x) {}
            }
            if (video.paused) safePlay(video);
          };

          const loop = () => { try { tick(); } catch (e) {} setTimeout(loop, document.hidden ? 1000 : 250); };
          loop();
        })();
        """;
}
