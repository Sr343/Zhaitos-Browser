// Zhaid Browser - Protección dentro de la página: WebRTC sin IP local, dispositivos ocultos,
// permisos no expuestos y anti-huella digital (aleatoriza canvas, WebGL y audio por sitio, como Brave).
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal static class Guard
{
    /// <summary>Semilla aleatoria por sesión: la huella cambia cada vez que abres el navegador.</summary>
    public static readonly string SessionSeed = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private static readonly HashSet<string> CheckedProfiles = new();


    public static bool IsFingerprintOff(string? host) =>
        !string.IsNullOrEmpty(host) &&
        Shared.Settings.FingerprintOff.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                                                 host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    public static string BuildScript() =>
        Script.Replace("__SEED__", SessionSeed)
              .Replace("__ENABLED__", Shared.Settings.FingerprintProtection ? "true" : "false")
              .Replace("__OFF__", JsonSerializer.Serialize(Shared.Settings.FingerprintOff));

    /// <summary>Una vez por perfil y sesión: quita los permisos de cámara, micrófono, ubicación y similares que hubieran quedado guardados.</summary>
    public static async Task PrepareProfileAsync(CoreWebView2 c)
    {
        var profile = c.Profile;
        string key = profile.ProfileName + (profile.IsInPrivateModeEnabled ? "#privado" : "");
        lock (CheckedProfiles)
            if (!CheckedProfiles.Add(key)) return;

        try
        {
            var sensitive = new[]
            {
                CoreWebView2PermissionKind.Camera, CoreWebView2PermissionKind.Microphone,
                CoreWebView2PermissionKind.Geolocation, CoreWebView2PermissionKind.Notifications,
                CoreWebView2PermissionKind.ClipboardRead
            };
            var settings = await profile.GetNonDefaultPermissionSettingsAsync();
            foreach (var s in settings)
            {
                if (sensitive.Contains(s.PermissionKind) && s.PermissionState == CoreWebView2PermissionState.Allow)
                    await profile.SetPermissionStateAsync(s.PermissionKind, s.PermissionOrigin,
                        CoreWebView2PermissionState.Default);
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    private const string Script = @"(() => {
  const SEED = '__SEED__';
  const ENABLED = __ENABLED__;
  const OFFLIST = __OFF__;
  const host = location.hostname || '';
  const parts = host.split('.');
  const site = parts.length > 1 ? parts.slice(-2).join('.') : host;
  const def = (o, p, d) => { try { Object.defineProperty(o, p, Object.assign({ configurable: true }, d)); } catch (e) {} };

  // ── WebRTC: nunca exponer la IP local (candidatos 'host') ──
  try {
    const P = window.RTCPeerConnection;
    if (P) {
      const bad = (c) => typeof c === 'string' && c.indexOf(' typ host') > 0;
      const strip = (sdp) => typeof sdp === 'string'
        ? sdp.split('\r\n').filter(l => !(l.indexOf('a=candidate') === 0 && bad(l))).join('\r\n') : sdp;
      const ok = (e) => !e || !e.candidate || !bad(e.candidate.candidate);
      ['localDescription', 'currentLocalDescription', 'pendingLocalDescription'].forEach(name => {
        const d = Object.getOwnPropertyDescriptor(P.prototype, name);
        if (!d || !d.get) return;
        def(P.prototype, name, { get: function () {
          const v = d.get.call(this);
          return v && v.sdp ? new RTCSessionDescription({ type: v.type, sdp: strip(v.sdp) }) : v;
        } });
      });
      const ael = P.prototype.addEventListener;
      P.prototype.addEventListener = function (t, fn, o) {
        if (t === 'icecandidate' && typeof fn === 'function') { const f = fn; fn = function (e) { if (ok(e)) return f.call(this, e); }; }
        return ael.call(this, t, fn, o);
      };
      const oi = Object.getOwnPropertyDescriptor(P.prototype, 'onicecandidate');
      if (oi && oi.set) def(P.prototype, 'onicecandidate', { get: oi.get, set: function (f) {
        oi.set.call(this, typeof f === 'function' ? function (e) { if (ok(e)) return f.call(this, e); } : f);
      } });
    }
  } catch (e) {}

  // ── Dispositivos: sin nombres ni identificadores hasta que concedas cámara/micrófono ──
  try {
    const md = navigator.mediaDevices;
    if (md && md.enumerateDevices) {
      let granted = false;
      const en = md.enumerateDevices.bind(md);
      if (md.getUserMedia) {
        const gum = md.getUserMedia.bind(md);
        md.getUserMedia = function (c) { return gum(c).then(s => { granted = true; return s; }); };
      }
      md.enumerateDevices = function () {
        return en().then(list => {
          if (granted) return list;
          const seen = {};
          return list.filter(d => !seen[d.kind] && (seen[d.kind] = true)).map(d => ({
            kind: d.kind, label: '', deviceId: '', groupId: '',
            toJSON() { return { kind: this.kind, label: '', deviceId: '', groupId: '' }; }
          }));
        });
      };
    }
  } catch (e) {}

  // ── Permisos: nunca anunciar 'concedido' de forma permanente ──
  try {
    const perms = navigator.permissions;
    if (perms && perms.query) {
      const q = perms.query.bind(perms);
      const hide = ['camera', 'microphone', 'geolocation', 'notifications', 'clipboard-read'];
      perms.query = function (d) {
        const n = d && d.name;
        return q(d).then(r => hide.indexOf(n) >= 0 && r.state === 'granted'
          ? Object.create(r, { state: { value: 'prompt', enumerable: true } }) : r);
      };
    }
  } catch (e) {}

  // ── Anti-huella (Brave-like): ruido estable por sitio y sesión ──
  if (!ENABLED || OFFLIST.some(h => host === h || host.endsWith('.' + h))) return;

  let base = 2166136261;
  const key = SEED + '|' + site;
  for (let i = 0; i < key.length; i++) base = Math.imul(base ^ key.charCodeAt(i), 16777619) >>> 0;
  const rng = (s) => () => { s = (s + 0x6D2B79F5) >>> 0; let t = Math.imul(s ^ (s >>> 15), 1 | s); t ^= t + Math.imul(t ^ (t >>> 7), 61 | t); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };

  const farble = (data) => {
    const r = rng(base);
    for (let i = 0; i < data.length; i += 4) {
      if (r() < 0.03) data[i + ((r() * 3) | 0)] ^= 1;
    }
  };

  try {
    const C2D = CanvasRenderingContext2D.prototype;
    const gid = C2D.getImageData;
    C2D.getImageData = function () { const img = gid.apply(this, arguments); try { farble(img.data); } catch (e) {} return img; };

    const noisy = (canvas) => {
      try {
        const w = canvas.width, h = canvas.height;
        if (!w || !h || w * h > 4000000) return canvas;
        const c = document.createElement('canvas');
        c.width = w; c.height = h;
        const x = c.getContext('2d');
        x.drawImage(canvas, 0, 0);
        const img = gid.call(x, 0, 0, w, h);
        farble(img.data);
        x.putImageData(img, 0, 0);
        return c;
      } catch (e) { return canvas; }
    };
    const HC = HTMLCanvasElement.prototype;
    const tdu = HC.toDataURL, tb = HC.toBlob;
    HC.toDataURL = function () { return tdu.apply(noisy(this), arguments); };
    HC.toBlob = function () { return tb.apply(noisy(this), arguments); };
  } catch (e) {}

  try {
    const patchGL = (proto) => {
      if (!proto) return;
      const gp = proto.getParameter;
      proto.getParameter = function (p) {
        if (p === 37445) return 'Google Inc.';
        if (p === 37446) return 'ANGLE (Generic GPU Direct3D11)';
        return gp.apply(this, arguments);
      };
      const rp = proto.readPixels;
      proto.readPixels = function () {
        const out = rp.apply(this, arguments);
        try { const buf = arguments[6]; if (buf && buf.length) farble(buf); } catch (e) {}
        return out;
      };
    };
    patchGL(window.WebGLRenderingContext && WebGLRenderingContext.prototype);
    patchGL(window.WebGL2RenderingContext && WebGL2RenderingContext.prototype);
  } catch (e) {}

  try {
    const done = new WeakSet();
    const AB = AudioBuffer.prototype;
    const gcd = AB.getChannelData;
    AB.getChannelData = function () {
      const d = gcd.apply(this, arguments);
      if (!done.has(d)) { done.add(d); const r = rng(base ^ 0x9e3779b9); for (let i = 0; i < d.length; i += 97) d[i] += (r() - 0.5) * 1e-7; }
      return d;
    };
    const AN = AnalyserNode.prototype;
    const gff = AN.getFloatFrequencyData;
    AN.getFloatFrequencyData = function (a) { gff.apply(this, arguments); const r = rng(base ^ 0x85ebca6b); for (let i = 0; i < a.length; i += 7) a[i] += (r() - 0.5) * 1e-4; };
  } catch (e) {}

  try {
    def(Navigator.prototype, 'hardwareConcurrency', { get: () => 4 });
    if ('deviceMemory' in navigator) def(Navigator.prototype, 'deviceMemory', { get: () => 8 });
  } catch (e) {}
})();";
}
