// Zhaitos Browser - Ventana principal
// Interfaz de tres columnas estilo editor retro: navegación y pestañas | vista web | mapa y estado del motor.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using ZhaidBrowser.Security.Vault;

namespace ZhaidBrowser;

internal sealed class BrowserTab
{
    public required WebView2 View { get; init; }
    public required Panel Row { get; init; }
    public required Button Header { get; init; }
    public required Button CloseButton { get; init; }
    public DateTime LastActive { get; set; } = DateTime.UtcNow;
    public bool Suspended { get; set; }
    public DateTime SuspendedAt { get; set; } = DateTime.MinValue;
    /// <summary>V78 · Pestaña liberada: su página se descargó; LazyUrl guarda la dirección para recargarla.</summary>
    public bool Discarded { get; set; }
    /// <summary>V81 · Título visible conservado mientras WebView2 está internamente en about:blank.</summary>
    public string DiscardedTitle { get; set; } = "";
    public double DiscardedScroll { get; set; }
    public bool Pinned { get; set; }
    /// <summary>Hay un video de esta pestaña en Picture-in-Picture: no se debe suspender.</summary>
    public bool PipActive { get; set; }
    public bool Muted { get; set; }
    public bool Audio { get; set; }
    /// <summary>Pestaña restaurada que aún no se ha cargado: se carga al seleccionarla.</summary>
    public string? LazyUrl { get; set; }
    public string? ZoomHost { get; set; }
    public bool InitStarted { get; set; }
    public bool Detached { get; set; }
    public System.Windows.Forms.Timer? NavTimer { get; set; }
    public string? NavTarget { get; set; }
    public bool SafeNav { get; set; }
    public bool WatchRetried { get; set; }
    public bool ScriptletBusy { get; set; }
    public string? ScriptletHost { get; set; }
    public bool MediaGranted { get; set; }
    public bool Loading { get; set; }
    public CancellationTokenSource Lifetime { get; } = new();
    public DateTime LastProcessRecovery { get; set; } = DateTime.MinValue;
    public string? UpgradedFrom { get; set; }
    public string? GuardScriptId { get; set; }
    public string? DetectScriptId { get; set; }
    public string? YtScriptId { get; set; }
    public string? ScriptletId { get; set; }
    public Uri? NavUri { get; set; }
    public string? FlagsUrl { get; set; }
    public PageFlags Flags { get; set; }
    public bool IsLibrary { get; set; }
    public LibBridge? Lib { get; set; }
    public string? LastLinkUrl { get; set; }
    public DateTime LastLinkTime { get; set; } = DateTime.MinValue;
    public string Title { get; set; } = "Nueva pestaña";
}

internal sealed class BrowserForm : Form
{
    private const string FormScript = @"(() => {
  if (window.top !== window) return;
  const send = (form) => {
    if (!form || !form.querySelector) return;
    const pw = form.querySelector('input[type=password]');
    if (!pw || !pw.value) return;
    const ins = Array.from(form.querySelectorAll('input'));
    const i = ins.indexOf(pw);
    let user = '';
    for (let k = i - 1; k >= 0; k--) {
      const ty = (ins[k].type || 'text').toLowerCase();
      if (['text', 'email', 'tel'].includes(ty) && ins[k].value) { user = ins[k].value; break; }
    }
    const act = form.getAttribute('action');
    let action = location.href;
    try { if (act) action = new URL(act, location.href).href; } catch (x) {}
    window.chrome.webview.postMessage({ kind: 'zb-cred', user: user, pass: pw.value, action: action });
  };
  document.addEventListener('submit', (e) => { try { send(e.target); } catch (x) {} }, true);
  document.addEventListener('click', (e) => {
    try {
      const b = e.target && e.target.closest ? e.target.closest('button, input[type=submit]') : null;
      if (b && b.form) send(b.form);
    } catch (x) {}
  }, true);
  document.addEventListener('keydown', (e) => {
    try { if (e.key === 'Enter' && e.target && e.target.form) send(e.target.form); } catch (x) {}
  }, true);
})();";

    private const string ShortcutScript = @"(() => {
  if (window.top !== window || window.__zbShortcuts) return;
  window.__zbShortcuts = true;
  addEventListener('keydown', (e) => {
    const k = (e.key || '').toLowerCase();
    let cmd = '';
    if (e.ctrlKey && e.shiftKey && k === 't') cmd='reopen';
    else if (e.ctrlKey && e.shiftKey && k === 'n') cmd='private';
    else if (e.ctrlKey && e.shiftKey && k === 'b') cmd='library';
    else if (e.ctrlKey && e.altKey && k === 'p') cmd='pip';
    else if (e.ctrlKey && k === 't') cmd='newtab';
    else if (e.ctrlKey && k === 'w') cmd='closetab';
    else if (e.ctrlKey && (k === 'l' || k === 'k')) cmd='address';
    else if (e.ctrlKey && k === 'f') cmd='find';
    else if (e.ctrlKey && k === 'd') cmd='favorite';
    else if (e.ctrlKey && k === 'h') cmd='history';
    else if (e.ctrlKey && k === 'j') cmd='downloads';
    else if (e.ctrlKey && k === 'p') cmd='print';
    else if (e.ctrlKey && k === 'r') cmd='reload';
    else if (k === 'f3') cmd=e.shiftKey?'findprev':'findnext';
    else if (e.altKey && k === 'arrowleft') cmd='back';
    else if (e.altKey && k === 'arrowright') cmd='forward';
    if (!cmd) return;
    e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation();
    try { chrome.webview.postMessage({kind:'zb-shortcut',user:cmd,pass:'',action:''}); } catch(x) {}
  }, true);
})();";

    private const string MenuDismissScript = @"(() => {
  if (window.top !== window || window.__zbDismissMenu) return;
  window.__zbDismissMenu = true;
  const dismiss=()=>{ try { chrome.webview.postMessage({kind:'zb-dismiss-menu',user:'',pass:'',action:''}); } catch(e){} };
  document.addEventListener('pointerdown', dismiss, true);
  document.addEventListener('mousedown', dismiss, true);
  document.addEventListener('touchstart', dismiss, true);
})();";

    /// <summary>Avisa de los enlaces que el usuario abre de verdad (clic en enlace, Ctrl+clic, clic central).</summary>
    private const string LinkScript = @"(() => {
  if (window.top !== window) return;
  const report = (e) => {
    try {
      const a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
      if (!a) return;
      const newTab = a.target === '_blank' || e.ctrlKey || e.shiftKey || e.metaKey || e.button === 1;
      if (!newTab) return;
      window.chrome.webview.postMessage({ kind: 'zb-link', user: a.href, pass: '', action: '' });
    } catch (x) {}
  };
  document.addEventListener('click', report, true);
  document.addEventListener('auxclick', report, true);
})();";

    /// <summary>V99 · Control de dialogos JavaScript abusivos. Mantiene el primer dialogo iniciado por una accion real y suprime rafagas que bloquean la pagina.</summary>
    private const string DialogGuardScript = @"(() => {
  if (window.top !== window || window.__zbDialogGuard) return;
  window.__zbDialogGuard = true;

  let gestureUntil = 0;
  let burstStart = 0;
  let burstCount = 0;
  const arm = () => { gestureUntil = Date.now() + 1800; };
  addEventListener('pointerdown', arm, true);
  addEventListener('keydown', arm, true);
  addEventListener('auxclick', arm, true);

  const allowed = () => {
    const now = Date.now();
    if (now > gestureUntil) return false;
    if (now - burstStart > 2500) { burstStart = now; burstCount = 0; }
    return ++burstCount <= 2;
  };

  try {
    const nativeAlert = window.alert.bind(window);
    window.alert = function(message) { if (allowed()) return nativeAlert(message); };
  } catch (e) {}
  try {
    const nativeConfirm = window.confirm.bind(window);
    window.confirm = function(message) { return allowed() ? nativeConfirm(message) : false; };
  } catch (e) {}
  try {
    const nativePrompt = window.prompt.bind(window);
    window.prompt = function(message, value) { return allowed() ? nativePrompt(message, value) : null; };
  } catch (e) {}

})();";

    /// <summary>V94/V96 · Anti secuestro de clics (sitios como JKAnime): ventana falsa para window.open, enlaces internos sin manejadores publicitarios, capas invisibles, falsos cuadros de «Atención» y avisos de «Tengo 18 años» fuera.</summary>
    private const string ClickGuardScript = @"(() => {
  if (window.top !== window) return;
  const HOSTS = ['jkanime.net'];
  const host = (location.hostname || '').toLowerCase();
  if (!HOSTS.some(x => host === x || host.endsWith('.' + x))) return;

  const shadowHosts = [];
  try {
    const origAttach = Element.prototype.attachShadow;
    Element.prototype.attachShadow = function (init) {
      const root = origAttach.call(this, Object.assign({}, init, { mode: 'open' }));
      try { shadowHosts.push(this); } catch (e) {}
      return root;
    };
  } catch (e) {}

  const sameSite = (u) => {
    try {
      const h = new URL(u, location.href).hostname.toLowerCase();
      return h === host || h.endsWith('.' + host) || host.endsWith('.' + h);
    } catch (e) { return false; }
  };

  // 1) window.open: el navegador bloquea la ventana y la pagina recibe null, asi que el script publicitario
  //    lo vuelve a intentar en cada clic. Se le entrega una ventana falsa para que de el intento por bueno.
  const fake = () => ({ closed: false, focus() {}, blur() {}, close() {}, postMessage() {}, location: { href: '' }, document: {} });
  const origOpen = window.open;
  if (typeof origOpen === 'function') {
    window.open = new Proxy(origOpen, {
      apply(target, self, args) {
        let w = null;
        try { w = Reflect.apply(target, self, args); } catch (e) {}
        return w || fake();
      }
    });
  }

  // 2) Clic normal sobre un enlace del propio sitio: se navega sin que corran los manejadores publicitarios.
  //    Este oyente se registra antes que los de la pagina; no cancela la accion (el enlace se sigue).
  const guard = (e) => {
    try {
      if (!e.isTrusted || (e.button || 0) !== 0 || e.ctrlKey || e.shiftKey || e.metaKey || e.altKey) return;
      const a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
      if (!a) return;
      const t = (a.getAttribute('target') || '').toLowerCase();
      if (t && t !== '_self') return;
      const href = a.getAttribute('href') || '';
      if (!href || href.charAt(0) === '#' || /^(javascript|mailto|tel|blob|data):/i.test(href) || a.hasAttribute('download')) return;
      if (!sameSite(a.href)) return;
      e.stopImmediatePropagation();
    } catch (x) {}
  };
  ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click'].forEach(n => window.addEventListener(n, guard, true));

  // 3) Capas invisibles a pantalla completa que se colocan encima de la pagina para robar el clic.
  const isOverlay = (el) => {
    if (!(el instanceof HTMLElement) || el === document.body || el === document.documentElement) return false;
    const tag = el.tagName;
    if (tag !== 'DIV' && tag !== 'A' && tag !== 'SPAN' && tag !== 'INS') return false;
    const cs = getComputedStyle(el);
    if (cs.position !== 'fixed' && cs.position !== 'absolute') return false;
    if (cs.display === 'none' || cs.visibility === 'hidden') return false;
    const z = parseInt(cs.zIndex, 10);
    if (!(z >= 1000)) return false;
    const r = el.getBoundingClientRect();
    if (r.width < innerWidth * 0.85 || r.height < innerHeight * 0.85) return false;
    if ((el.textContent || '').trim().length > 0) return false;
    if (el.querySelector('video, audio, canvas, input, textarea, select, button, form, img, iframe')) return false;
    const bg = cs.backgroundColor;
    const clear = bg === 'rgba(0, 0, 0, 0)' || bg === 'transparent' || parseFloat(cs.opacity) < 0.1;
    return clear && cs.backgroundImage === 'none';
  };
  const sweep = () => {
    try {
      [document.body, document.documentElement].forEach(root => {
        if (!root) return;
        Array.prototype.slice.call(root.children).forEach(el => { try { if (isOverlay(el)) el.remove(); } catch (x) {} });
      });
    } catch (x) {}
  };

  // 4) Falsos cuadros de Atencion / Haz clic en Mas para continuar y avisos de permisos que son anuncios.
  const Q = '[^\\w\\s]{0,2}';
  const AD_TEXT = [
    { re: new RegExp('haz\\s+cl[i\u00ed]c?k?\\s+en\\s+' + Q + '(m[a\u00e1]s|continuar|permitir|allow|aceptar|siguiente)', 'i'), ctl: true },
    { re: new RegExp('(presiona|pulsa|toca|click|clic)\\s+(en\\s+)?' + Q + '(permitir|allow)\\b', 'i'), ctl: true },
    { re: new RegExp('para\\s+continuar\\s*,?\\s*(haz|pulsa|presiona)', 'i'), ctl: true },
    { re: new RegExp('^\\s*tengo\\s+18\\s+a[n\u00f1]os\\.?\\s*$', 'i'), ctl: false },
    { re: new RegExp('^\\s*salida\\.?\\s*$', 'i'), ctl: false },
    { re: new RegExp('^\\s*(soy\\s+mayor\\s+de\\s+edad|i\\s+am\\s+18\\+?|enter|entrar)\\.?\\s*$', 'i'), ctl: false }
  ];
  const textOf = (el) => {
    let t = '';
    try { t = el.textContent || ''; } catch (x) {}
    try { if (el.shadowRoot) t += ' ' + (el.shadowRoot.textContent || ''); } catch (x) {}
    return t;
  };
  const isFloating = (el) => {
    try {
      const cs = getComputedStyle(el);
      if (cs.position !== 'fixed' && cs.position !== 'absolute') return false;
      const z = parseInt(cs.zIndex, 10);
      return z >= 1000;
    } catch (x) { return false; }
  };
  const smallCard = (el) => {
    try {
      const r = el.getBoundingClientRect();
      return r.width > 0 && r.height > 0 && r.width < innerWidth * 0.7 && r.height < innerHeight * 0.7;
    } catch (x) { return false; }
  };
  const hasControls = (el) => {
    try { return !!el.querySelector('button, [role=button], a, input[type=button]') || !!(el.shadowRoot && el.shadowRoot.querySelector('button, [role=button], a')); } catch (x) { return false; }
  };
  // Sube desde el elemento con el texto hasta el contenedor flotante mas externo (y limpia envolturas vacias).
  const topFloating = (el) => {
    let hit = null, cur = el;
    while (cur && cur !== document.body && cur !== document.documentElement) {
      if (isFloating(cur)) hit = cur;
      cur = cur.parentElement;
    }
    while (hit && hit.parentElement && hit.parentElement !== document.body && hit.parentElement !== document.documentElement &&
           hit.parentElement.childElementCount === 1 && (textOf(hit.parentElement).length - textOf(hit).length) < 5) hit = hit.parentElement;
    return hit;
  };
  const killAdCard = (el) => {
    try {
      if (!(el instanceof HTMLElement)) return false;
      const t = textOf(el);
      if (t.length === 0 || t.length > 600) return false;
      const rule = AD_TEXT.find(r => r.re.test(t));
      if (!rule) return false;
      if (rule.ctl && !hasControls(el)) return false;
      const box = topFloating(el);
      if (!box || !smallCard(box)) return false;
      box.remove();
      return true;
    } catch (x) { return false; }
  };
  // Elementos pegados directamente a body/html con z-index maximo (tecnica tipica de anuncios): fuera,
  // salvo que contengan video, audio, canvas o campos de texto.
  const killMaxZ = (el) => {
    try {
      if (!(el instanceof HTMLElement)) return false;
      const p = el.parentElement;
      if (p !== document.body && p !== document.documentElement) return false;
      const cs = getComputedStyle(el);
      if (cs.position !== 'fixed' && cs.position !== 'absolute') return false;
      if (!(parseInt(cs.zIndex, 10) >= 2147483000)) return false;
      if (el.querySelector('video, audio, canvas, input, textarea, select')) return false;
      const r = el.getBoundingClientRect();
      if (r.width <= 0 || r.height <= 0) return false;
      el.remove();
      return true;
    } catch (x) { return false; }
  };
  // Anuncios escondidos en un shadow root (el anfitrion no tiene texto propio): fuera si cuelgan de body/html y tienen botones.
  const killShadowAds = () => {
    for (let i = shadowHosts.length - 1; i >= 0; i--) {
      const h = shadowHosts[i];
      try {
        if (!h.isConnected) { shadowHosts.splice(i, 1); continue; }
        const p = h.parentElement;
        if (p !== document.body && p !== document.documentElement) continue;
        if (!h.shadowRoot || !h.shadowRoot.querySelector('button, [role=button], a')) continue;
        h.remove(); shadowHosts.splice(i, 1);
      } catch (x) {}
    }
  };
  const scanTop = () => {
    try {
      [document.body, document.documentElement].forEach(root => {
        if (!root) return;
        Array.prototype.slice.call(root.children).forEach(el => { if (!killMaxZ(el)) killAdCard(el); });
      });
      killShadowAds();
    } catch (x) {}
  };
  const killAdFrame = (el) => {
    try {
      if (!(el instanceof HTMLElement) || el.tagName !== 'IFRAME') return false;
      if (!isFloating(el) || !smallCard(el)) return false;
      const src = el.getAttribute('src') || '';
      if (!/^https?:/i.test(src) && src !== '') return false;
      if (src && sameSite(src)) return false;
      el.remove();
      return true;
    } catch (x) { return false; }
  };
  const scanSubtree = (root) => {
    try {
      if (!(root instanceof HTMLElement)) return;
      if (killMaxZ(root) || killAdFrame(root) || killAdCard(root)) return;
      const list = root.querySelectorAll ? root.querySelectorAll('div, section, aside, dialog, iframe, [role=dialog], [role=alertdialog]') : [];
      const max = Math.min(list.length, 400);
      for (let i = 0; i < max; i++) { if (!killMaxZ(list[i]) && !killAdFrame(list[i])) killAdCard(list[i]); }
    } catch (x) {}
  };
  let pend = false;
  const sched = () => { if (!pend) { pend = true; setTimeout(() => { pend = false; sweep(); }, 250); } };
  const start = () => {
    sweep();
    scanSubtree(document.body);
    scanTop();
    try {
      new MutationObserver((recs) => {
        sched();
        for (let i = 0; i < recs.length && i < 60; i++) {
          const added = recs[i].addedNodes;
          for (let k = 0; k < added.length && k < 20; k++) scanSubtree(added[k]);
        }
        scanTop();
      }).observe(document.documentElement, { childList: true, subtree: true });
    } catch (x) {}
    // Primer minuto: revision completa cada 1,5 s. Despues: solo los hijos directos de body/html cada 4 s (liviano).
    let n = 0;
    const iv = setInterval(() => { sweep(); scanSubtree(document.body); scanTop(); if (++n >= 40) clearInterval(iv); }, 1500);
    setInterval(scanTop, 4000);
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
";

    /// <summary>Global Privacy Control + ocultación de huecos de anuncios.</summary>
    private const string PrivacyScript = @"(() => {
  try { Object.defineProperty(Navigator.prototype, 'globalPrivacyControl', { get: () => true, configurable: true }); } catch (e) {}
  const css = 'ins.adsbygoogle,.adsbygoogle,[id^=""google_ads_""],[id^=""div-gpt-ad""],iframe[src*=""doubleclick.net""],' +
    'iframe[src*=""googlesyndication""],[data-ad-slot],[data-google-query-id],amp-ad,amp-embed,.ad-slot,.adsbox,#ad-banner{display:none!important}';
  const apply = () => {
    try { const s = new CSSStyleSheet(); s.replaceSync(css); document.adoptedStyleSheets = [...document.adoptedStyleSheets, s]; }
    catch (e) { try { const st = document.createElement('style'); st.textContent = css; (document.head || document.documentElement).appendChild(st); } catch (x) {} }
  };
  if (document.documentElement) apply(); else document.addEventListener('DOMContentLoaded', apply);
})();";

    /// <summary>Argumentos del motor: sin pings, sin sincronización, sin envío de datos de autorrelleno, WebRTC sin IP local.</summary>
    internal const string BaseEngineArgs =
        "--no-pings --disable-sync --disable-domain-reliability " +
        "--force-webrtc-ip-handling-policy=default_public_interface_only " +
        "--disable-features=AutofillServerCommunication,MediaRouter,OptimizationHints,InterestFeedContentSuggestions";

    private const string IdentityFillBody =
        "let n=0;const set=(el,v)=>{if(!v||el.value)return;const pr=el.tagName==='TEXTAREA'?HTMLTextAreaElement.prototype:" +
        "el.tagName==='SELECT'?HTMLSelectElement.prototype:HTMLInputElement.prototype;" +
        "Object.getOwnPropertyDescriptor(pr,'value').set.call(el,v);el.dispatchEvent(new Event('input',{bubbles:true}));" +
        "el.dispatchEvent(new Event('change',{bubbles:true}));n++;};" +
        "document.querySelectorAll('input,textarea').forEach(el=>{const t=(el.type||'text').toLowerCase();" +
        "if(['password','hidden','submit','button','checkbox','radio','file'].includes(t)||el.disabled||el.readOnly)return;" +
        "const ac=(el.autocomplete||'').toLowerCase();" +
        "const k=((el.name||'')+' '+(el.id||'')+' '+(el.placeholder||'')+' '+(el.getAttribute('aria-label')||'')).toLowerCase();" +
        "if(ac.includes('email')||t==='email'||/e-?mail|correo/.test(k))set(el,d.email);" +
        "else if(ac.includes('tel')||t==='tel'||/phone|tel[eé]f|m[oó]vil|celular/.test(k))set(el,d.phone);" +
        "else if(ac.includes('postal')||/zip|postal|c[oó]digo.?postal/.test(k))set(el,d.postal);" +
        "else if(ac.includes('address-level2')||/ciudad|city|localidad|municipio/.test(k))set(el,d.city);" +
        "else if(ac.includes('country')||/pa[ií]s|country/.test(k))set(el,d.country);" +
        "else if(ac.includes('street')||ac.includes('address-line1')||/direcci[oó]n|address|calle|domicilio/.test(k))set(el,d.address);" +
        "else if(ac==='name'||(/nombre|full.?name|^name|\\bname\\b/.test(k)&&!/user|usuario|login/.test(k)))set(el,d.name);});return n;";

    private const string FillScriptBody =
        "const pw=document.querySelector('input[type=password]');if(!pw)return false;" +
        "const set=(el,v)=>{const d=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value');" +
        "d.set.call(el,v);el.dispatchEvent(new Event('input',{bubbles:true}));el.dispatchEvent(new Event('change',{bubbles:true}));};" +
        "const ins=Array.from(document.querySelectorAll('input'));const i=ins.indexOf(pw);" +
        "if(u){for(let k=i-1;k>=0;k--){const ty=(ins[k].type||'text').toLowerCase();" +
        "if(['text','email','tel'].includes(ty)){set(ins[k],u);break;}}}" +
        "set(pw,p);return true;";

    private readonly bool _isPrivate;
    /// <summary>La primera ventana normal abierta hace de principal (motor adaptativo, escudo).</summary>
    private bool _isPrimary => !_isPrivate && Shared.Windows.FirstOrDefault(w => !w._isPrivate) == this;
    private readonly List<BrowserTab> _tabs = new();
    private BrowserTab? _current;
    private DateTime _lastCredPrompt = DateTime.MinValue;
    private int _keysHere;

    private readonly ToolTip _tips = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 10_000 };
    private readonly System.Windows.Forms.Timer _flashTimer = new() { Interval = 2200 };
    private readonly Panel _host = new() { Dock = DockStyle.Fill, BackColor = Ui.Bg };

    private TextBox _addr = null!;
    private OmniboxController? _omnibox;
    private OmniboxController? _searchOmnibox;
    private Label _enginePicker = null!;
    private TextBox _search = null!;
    private FlowLayoutPanel _tabList = null!;
    private FlowLayoutPanel _quick = null!;
    private Label _lblView = null!;
    private Label _lblLock = null!;
    private Label _lblTabsHeader = null!;
    private Label _lblFace = null!;
    private Label _lblPhrase = null!;
    private Label _lblStats = null!;
    private string _keysText = "Llaves";
    private bool _keysGood;
    private Button _menuBtn = null!;
    private Control _topBar = null!;
    private Panel _strip = null!;
    private Button _newTabBtn = null!;
    private Panel _tabsSection = null!;
    private Panel _bar = null!;
    private Panel _navClassic = null!;
    private bool _sizing;
    private static readonly Font ClassicFont = new("Segoe UI", 9f);
    private static readonly Font ClassicAddrFont = new("Segoe UI", 9.5f);
    private static readonly Font ClassicIconFont = new("Segoe UI Symbol", 11f);
    // V89 · Fuentes legibles para la interfaz Clásica (la tipografía de máquina de escribir se ve cortada a tamaños pequeños).
    private static readonly Font ClassicStatusFont = new("Segoe UI Semibold", 8f);
    private static readonly Font ClassicPickerFont = new("Segoe UI Semibold", 9f);
    private static readonly Font ClassicCloseFont = new("Segoe UI", 11f);
    private static readonly Color TabIdleDim = Color.FromArgb(155, 155, 155);

    // V93 · Interfaz Clásica: cada caja mide lo que mide su texto más unos pocos píxeles de margen (el texto queda centrado).
    private static int ClassicStatusH => ClassicStatusFont.Height + Ui.S(4);
    private static int ClassicStripH => ClassicFont.Height + Ui.S(6);
    private bool _addrFitHooked;

    /// <summary>V87 · true cuando el usuario eligió la interfaz Clásica (pestañas arriba, sin paneles laterales).</summary>
    private static bool UiClassic => string.Equals(Shared.Settings.UiMode, "classic", StringComparison.OrdinalIgnoreCase);
    private Button _btnProfile = null!;
    private Button _pipBtn = null!;
    private Control _bottomBar = null!;
    private ContextMenuStrip? _activeMenu;

    private Panel _winControls = null!;
    private Button _winMin = null!, _winMax = null!, _winClose = null!;
    private const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDOWN = 0xA1, WM_GETMINMAXINFO = 0x0024;
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int cbSize; public NativeRect rcMonitor; public NativeRect rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo { public NativePoint Reserved; public NativePoint MaxSize; public NativePoint MaxPosition; public NativePoint MinTrackSize; public NativePoint MaxTrackSize; }
    private const int HTCAPTION=2, HTLEFT=10, HTRIGHT=11, HTTOP=12, HTTOPLEFT=13, HTTOPRIGHT=14, HTBOTTOM=15, HTBOTTOMLEFT=16, HTBOTTOMRIGHT=17;
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd,int msg,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_SHOWWINDOW = 0x0040, SWP_FRAMECHANGED = 0x0020;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // Solo WS_MINIMIZEBOX: permite minimizar/restaurar desde la barra de tareas
            // sin provocar que Windows dibuje la barra de titulo clasica ni deje la ventana en negro.
            cp.Style |= WS_MINIMIZEBOX;
            return cp;
        }
    }

    public BrowserForm(bool isPrivate, string? initialUrl = null, Point? openAt = null)
    {
        _isPrivate = isPrivate;
        _initialUrl = initialUrl;
        Shared.Windows.Add(this);

        Text = isPrivate ? "Zhaitos Browser — Ventana privada" : "Zhaitos Browser";
        Icon = Ui.AppIcon;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Ui.Bg;
        ForeColor = Ui.Fg;
        Font = Ui.Mono(9);
        MinimumSize = new Size(Ui.S(760), Ui.S(480));
        _openAt = openAt;
        if (openAt is Point at)
        {
            // Ventana separada: se crea normal y centrada en la pantalla destino; se maximiza al mostrarse.
            StartPosition = FormStartPosition.Manual;
            Bounds = CenteredOn(Screen.FromPoint(at));
            WindowState = FormWindowState.Normal;
        }
        else
        {
            WindowState = FormWindowState.Maximized;
        }
        Activated += (s, e) => EnsureOnScreen();
        ResizeEnd += (s, e) => EnsureOnScreen();
        FormClosed += (s, e) => { if (Shared.Windows.Count == 0) Application.Exit(); };

        _tips.OwnerDraw = true;
        _tips.Draw += (s, e) =>
        {
            using var b = new SolidBrush(Ui.Cell);
            e.Graphics.FillRectangle(b, e.Bounds);
            using var p = new Pen(Ui.Line);
            e.Graphics.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, e.Font, e.Bounds, Ui.Fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        };

        BuildLayout();

        if (_isPrimary && Enum.TryParse<PerfProfile>(Shared.Settings.ManualProfile, out var manual))
        {
            Shared.Engine.Manual = manual;
            Shared.Engine.ApplyManualNow();
        }

        _timer.Tick += (s, e) => Tick();
        _timer.Start();
        _flashTimer.Tick += (s, e) =>
        {
            _flashTimer.Stop();
            _flashTimer.Interval = 2200;
            _pendingPopup = null;
            _pendingDetect = null;
            _lblLock.Cursor = Cursors.Default;
            UpdateLock();
        };
        FormClosing += OnClosingWindow;
        Shared.Vault.Locked += OnVaultLocked;

        RebuildQuick();
        UpdateEnginePicker();
        UpdatePerf();

        // Restaurar pestañas: solo la primera se carga; el resto espera a que las selecciones.
        var restore = new List<Item>();
        if (!_isPrivate && _initialUrl == null && _openAt == null && Shared.Settings.RestoreSession && Shared.Windows.Count == 1)
        {
            try { restore = Extras.LoadSession().Where(x => Extras.IsRestorable(x.Url)).Take(12).ToList(); }
            catch { restore = new List<Item>(); }
        }
        if (restore.Count > 0)
        {
            NewTab(restore[0].Url);
            for (int k = 1; k < restore.Count; k++) NewTab(restore[k].Url, lazy: true, lazyTitle: restore[k].Title);
        }
        else
        {
            NewTab(_initialUrl);
        }
    }

    private readonly string? _initialUrl;

    // ═════════════════════════ Construcción de la interfaz (compacta) ═════════════════════════

    private const int LeftW = 172;
    private const int RightW = 160;

    private TableLayoutPanel _root = null!;

    // ───────────── Pantalla completa de vídeos (YouTube, reproductores, etc.) ─────────────
    private BrowserTab? _fullscreenTab;
    private FormBorderStyle _fsBorder;
    private FormWindowState _fsState;
    private Rectangle _fsBounds;

    private void SetVideoFullscreen(BrowserTab tab, bool on)
    {
        if (on)
        {
            if (_fullscreenTab != null) return;
            _fullscreenTab = tab;
            _fsBorder = FormBorderStyle;
            _fsState = WindowState;
            _fsBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;

            SuspendLayout();
            tab.View.Parent = this;
            tab.View.Dock = DockStyle.Fill;
            tab.View.Visible = true;
            _root.Visible = false;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            var monitorBounds = Screen.FromControl(this).Bounds;
            TopMost = true;
            Bounds = monitorBounds;
            SetWindowPos(Handle, HWND_TOPMOST, monitorBounds.Left, monitorBounds.Top, monitorBounds.Width, monitorBounds.Height, SWP_SHOWWINDOW | SWP_FRAMECHANGED);
            ResumeLayout(true);
            tab.View.BringToFront();
            tab.View.Focus();
        }
        else
        {
            if (_fullscreenTab == null) return;
            var t = _fullscreenTab;
            _fullscreenTab = null;

            SuspendLayout();
            TopMost = false;
            FormBorderStyle = _fsBorder;
            if (_fsState == FormWindowState.Maximized)
            {
                WindowState = FormWindowState.Normal;
                Bounds = _fsBounds;
                WindowState = FormWindowState.Maximized;
            }
            else
            {
                WindowState = _fsState;
                Bounds = _fsBounds;
            }
            if (!t.View.IsDisposed)
            {
                t.View.Parent = _host;
                t.View.Dock = DockStyle.Fill;
            }
            _root.Visible = true;
            ResumeLayout(true);
            if (_current != null) SelectTab(_current);
        }
    }

    private void ExitVideoFullscreen()
    {
        var c = _fullscreenTab?.View.CoreWebView2;
        if (c != null) _ = c.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()");
        if (_fullscreenTab != null) SetVideoFullscreen(_fullscreenTab, false);
    }
    private TableLayoutPanel _card = null!;
    private Control _left = null!;
    private Control _center = null!;
    private Control _right = null!;
    private Label _tgLeft = null!;
    private Label _tgRight = null!;
    private Label _tgFocus = null!;
    private bool _focus;

    private void BuildLayout()
    {
        Color frame = _isPrivate ? Ui.PrivateFrame : Ui.Line;

        _root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = Ui.Bg, ColumnCount = 1, RowCount = 1, Margin = Padding.Empty,
            Padding = new Padding(Ui.S(4), Ui.S(4), Ui.S(4), Ui.S(4))
        };
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var cardBorder = new Panel { Dock = DockStyle.Fill, BackColor = frame, Padding = new Padding(1), Margin = Padding.Empty };
        _card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = frame, ColumnCount = 3, RowCount = 2, Margin = Padding.Empty, Padding = Padding.Empty
        };
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(LeftW)));
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(RightW)));
        _card.RowCount = 4;
        _card.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(22)));
        _card.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        _card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _card.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(34)));

        var top = BuildTopBar();
        top.Margin = new Padding(0, 0, 0, 1);
        _card.Controls.Add(top, 0, 0);
        _card.SetColumnSpan(top, 3);
        _topBar = top;

        // V87 · Tira de pestañas horizontal de la interfaz Clásica (oculta en la interfaz Zhaitos).
        _strip = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Panel, Margin = new Padding(0, 0, 0, 1), Visible = false };
        _newTabBtn = Ui.BoxButton("+", () => NewTab(null));
        // V88 · El botón + va justo después de la última pestaña (la posición la calcula SizeRows).
        _newTabBtn.Dock = DockStyle.None;
        _newTabBtn.Width = Ui.S(30);
        _newTabBtn.Height = Ui.S(22);
        _newTabBtn.Margin = Padding.Empty;
        _newTabBtn.Text = "";
        _newTabBtn.Paint += (s, e) =>
        {
            // V89 · El + se dibuja centrado (con la letra quedaba más abajo que las pestañas).
            int len = Ui.S(10), th = Math.Max(2, Ui.S(2));
            int cx = _newTabBtn.Width / 2, cy = _newTabBtn.Height / 2;
            using var br = new SolidBrush(Ui.Fg);
            e.Graphics.FillRectangle(br, cx - len / 2, cy - th / 2, len, th);
            e.Graphics.FillRectangle(br, cx - th / 2, cy - len / 2, th, len);
        };
        _newTabBtn.BackColor = Ui.Cell;
        _newTabBtn.ForeColor = Ui.Fg;
        _newTabBtn.FlatAppearance.BorderSize = 1;
        _newTabBtn.FlatAppearance.BorderColor = Ui.Line;
        _newTabBtn.FlatAppearance.MouseOverBackColor = Ui.Hover;
        _tips.SetToolTip(_newTabBtn, "Nueva pestaña (Ctrl+T)");
        _strip.Controls.Add(_newTabBtn);
        _strip.Resize += (s, e) => SizeRows();
        _card.Controls.Add(_strip, 0, 1);
        _card.SetColumnSpan(_strip, 3);
        _winControls = BuildWindowControls();
        _topBar.Controls.Add(_winControls);
        _winControls.BringToFront();
        InstallCaptionDrag(_topBar);
        InstallCaptionDrag(_strip);

        _left = BuildLeft();
        _card.Controls.Add(_left, 0, 2);
        _center = BuildCenter();
        _card.Controls.Add(_center, 1, 2);
        _right = BuildRight();
        _right.Margin = Padding.Empty;
        _card.Controls.Add(_right, 2, 2);

        // V98 · Barra inferior principal: Ajustes, Biblioteca, Red y Escudo a un clic.
        _bottomBar = BuildBottomBar();
        _card.Controls.Add(_bottomBar, 0, 3);
        _card.SetColumnSpan(_bottomBar, 3);

        cardBorder.Controls.Add(_card);


        _root.Controls.Add(cardBorder, 0, 0);
        Controls.Add(_root);

        ApplyUiMode();
    }

    private Panel BuildWindowControls()
    {
        var p = new Panel { Dock = DockStyle.Right, Width = Ui.S(138), BackColor = Ui.Panel, Margin = Padding.Empty };
        Button W(string text, Action action, bool close=false) { var b=Ui.BoxButton(text,action); b.Dock=DockStyle.Right; b.Width=Ui.S(46); b.Margin=Padding.Empty; b.Padding=Padding.Empty; b.FlatAppearance.BorderSize=0; b.BackColor=Ui.Panel; b.ForeColor=Ui.Fg; b.Font=Ui.Type(9f,FontStyle.Regular); b.FlatAppearance.MouseOverBackColor=close?Color.FromArgb(196,43,28):Ui.Hover; b.FlatAppearance.MouseDownBackColor=close?Color.FromArgb(150,25,18):Ui.Cell; return b; }
        _winClose=W("×",Close,true); _winMax=W("□",ToggleIntegratedMaximize); _winMin=W("─",MinimizeMainWindow);
        p.Controls.Add(_winMin); p.Controls.Add(_winMax); p.Controls.Add(_winClose); return p;
    }
    // MAIN V139: preserve window state when Windows minimizes a borderless form.
    private bool _restoreMaximizedAfterMinimize;
    private bool _wasMinimized;
    private bool _lastNonMinimizedMaximized = true;
    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_MINIMIZE = 0xF020;
    private void MinimizeMainWindow()
    {
        if (IsDisposed) return;
        _restoreMaximizedAfterMinimize = WindowState == FormWindowState.Maximized;
        _wasMinimized = true;
        WindowState = FormWindowState.Minimized;
    }

    private void ToggleIntegratedMaximize()
    {
        // Maximizado nativo: WM_GETMINMAXINFO determina monitor, WorkingArea y barra de tareas.
        WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal
            : FormWindowState.Maximized;
        _lastNonMinimizedMaximized = WindowState == FormWindowState.Maximized;
        if (_winMax != null) _winMax.Text = _lastNonMinimizedMaximized ? "❐" : "□";
        PerformLayout();
        SizeRows();
        Invalidate(true);
    }
    private void InstallCaptionDrag(Control c) { c.MouseDown+=(s,e)=>{if(e.Button!=MouseButtons.Left)return;ReleaseCapture();SendMessage(Handle,WM_NCLBUTTONDOWN,(IntPtr)HTCAPTION,IntPtr.Zero);}; c.MouseDoubleClick+=(s,e)=>{if(e.Button==MouseButtons.Left)ToggleIntegratedMaximize();}; }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_SYSCOMMAND && (m.WParam.ToInt64() & 0xFFF0) == SC_MINIMIZE)
        {
            _restoreMaximizedAfterMinimize = WindowState == FormWindowState.Maximized;
            _wasMinimized = true;
        }
        if (m.Msg == WM_GETMINMAXINFO)
        {
            // Ventana borderless multi-monitor: usar GetMonitorInfo nativo (no fijar MaxTrackSize al monitor anterior).
            var mmi = Marshal.PtrToStructure<MinMaxInfo>(m.LParam);
            IntPtr hMon = MonitorFromWindow(Handle, MONITOR_DEFAULTTONEAREST);
            var mi = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                mmi.MaxPosition.X = mi.rcWork.Left - mi.rcMonitor.Left;
                mmi.MaxPosition.Y = mi.rcWork.Top - mi.rcMonitor.Top;
                mmi.MaxSize.X = mi.rcWork.Width;
                mmi.MaxSize.Y = mi.rcWork.Height;
                mmi.MaxTrackSize.X = Math.Max(mi.rcWork.Width, SystemInformation.VirtualScreen.Width);
                mmi.MaxTrackSize.Y = Math.Max(mi.rcWork.Height, SystemInformation.VirtualScreen.Height);
            }
            Marshal.StructureToPtr(mmi, m.LParam, true);
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            base.WndProc(ref m);
            if ((int)m.Result == 1)
            {
                Point p = PointToClient(Cursor.Position); int g = Math.Max(5, Ui.S(6));
                bool l=p.X<g, r=p.X>=ClientSize.Width-g, t=p.Y<g, b=p.Y>=ClientSize.Height-g;
                if(t&&l)m.Result=(IntPtr)HTTOPLEFT; else if(t&&r)m.Result=(IntPtr)HTTOPRIGHT; else if(b&&l)m.Result=(IntPtr)HTBOTTOMLEFT; else if(b&&r)m.Result=(IntPtr)HTBOTTOMRIGHT; else if(l)m.Result=(IntPtr)HTLEFT; else if(r)m.Result=(IntPtr)HTRIGHT; else if(t)m.Result=(IntPtr)HTTOP; else if(b)m.Result=(IntPtr)HTBOTTOM;
                else if (!UiClassic && _topBar != null)
                {
                    // V115: franja vacía de la cabecera Zhaitos = caption nativo.
                    // El centro señalado por el usuario puede arrastrar la ventana entre monitores.
                    Rectangle cap = RectangleToClient(_topBar.RectangleToScreen(_topBar.ClientRectangle));
                    Rectangle win = (_winControls != null && _winControls.Parent == _topBar) ? RectangleToClient(_winControls.RectangleToScreen(_winControls.ClientRectangle)) : Rectangle.Empty;
                    Rectangle focus = _tgFocus != null ? RectangleToClient(_tgFocus.RectangleToScreen(_tgFocus.ClientRectangle)) : Rectangle.Empty;
                    Rectangle rightToggle = _tgRight != null ? RectangleToClient(_tgRight.RectangleToScreen(_tgRight.ClientRectangle)) : Rectangle.Empty;
                    if (cap.Contains(p) && !win.Contains(p) && !focus.Contains(p) && !rightToggle.Contains(p)) m.Result = (IntPtr)HTCAPTION;
                }
            }
            return;
        }
        base.WndProc(ref m);
    }

    private static FlowLayoutPanel NavRow() => new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
        Anchor = AnchorStyles.None, BackColor = Ui.Bg, Margin = Padding.Empty
    };

    private Label Toggle(Action action, string tip)
    {
        var l = Ui.Link("", action, Ui.Type(7.5f, FontStyle.Bold), Ui.Fg2, new Padding(0));
        l.AutoSize = false;
        l.Dock = DockStyle.Left;
        l.Width = Ui.S(58);
        l.TextAlign = ContentAlignment.MiddleCenter;
        l.BackColor = Ui.Panel;
        _tips.SetToolTip(l, tip);
        return l;
    }

    private Control BuildTopBar()
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Panel, Padding = new Padding(Ui.S(2), 0, Ui.S(2), 0) };

        _tgLeft = Toggle(() => SetChrome(left: !Shared.Settings.ShowLeft), "Mostrar u ocultar panel izquierdo (Ctrl+1)");
        _tgRight = Toggle(() => SetChrome(right: !Shared.Settings.ShowRight), "Mostrar u ocultar panel derecho (Ctrl+2)");
        _tgFocus = Toggle(() => { _focus = !_focus; ApplyChrome(); }, "Modo foco: solo la página (F11)");
        foreach (var t in new[] { _tgRight, _tgFocus }) t.Dock = DockStyle.Right;

        _lblView = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Ui.Type(7.5f, FontStyle.Bold),
            ForeColor = Ui.Fg, AutoEllipsis = true, Padding = new Padding(Ui.S(6), 0, 0, 0)
        };
        _lblLock = new Label
        {
            Dock = DockStyle.Right, Width = Ui.S(300), TextAlign = ContentAlignment.MiddleRight,
            Font = Ui.Type(7.5f, FontStyle.Bold), ForeColor = Ui.Dim, Padding = new Padding(0, 0, Ui.S(8), 0)
        };
        _lblLock.Click += (s, e) => Ui.Run(OnLockClick);
        InstallCaptionDrag(_lblView);
        _lblLock.MouseDown += (s, e) => { if (e.Button != MouseButtons.Left || _lblLock.Cursor != Cursors.Default) return; ReleaseCapture(); SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero); };
        _lblLock.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left && _lblLock.Cursor == Cursors.Default) ToggleIntegratedMaximize(); };

        p.Controls.Add(_lblView);
        p.Controls.Add(_lblLock);
        p.Controls.Add(_tgFocus);
        p.Controls.Add(_tgRight);
        p.Controls.Add(_tgLeft);
        return p;
    }

    private void SetChrome(bool? left = null, bool? right = null)
    {
        _focus = false;
        if (left is bool l) Shared.Settings.ShowLeft = l;
        if (right is bool r) Shared.Settings.ShowRight = r;
        Store.Save("settings.json", Shared.Settings);
        foreach (var w in Shared.Windows.ToList()) w.ApplyChrome();
    }

    internal void ApplyChrome()
    {
        bool classic = UiClassic;
        bool l = !classic && Shared.Settings.ShowLeft && !_focus;
        bool r = !classic && Shared.Settings.ShowRight && !_focus;

        SuspendLayout();
        bool stripOn = classic && !_focus;
        _card.RowStyles[0].Height = classic ? ClassicStatusH : Ui.S(22);
        _card.RowStyles[1].Height = stripOn ? ClassicStripH + 1 : 0;
        bool onStart = _current?.View.CoreWebView2 == null || StartPage.IsStartPage(_current.View.CoreWebView2.Source);
        _card.RowStyles[3].Height = (!_focus && onStart) ? Ui.S(34) : 0;
        if (_bottomBar != null) _bottomBar.Visible = !_focus && onStart;
        _strip.Visible = stripOn;
        _card.ColumnStyles[0].Width = l ? Ui.S(LeftW) : 0;
        _card.ColumnStyles[2].Width = r ? Ui.S(RightW) : 0;
        _left.Visible = l;
        _right.Visible = r;
        _left.Margin = new Padding(0, 0, l ? 1 : 0, 0);
        _center.Margin = new Padding(0, 0, r ? 1 : 0, 0);
        ResumeLayout(true);

        _tgLeft.Text = l ? "[-] IZQ" : "[+] IZQ";
        _tgRight.Text = r ? "DER [-]" : "DER [+]";
        _tgFocus.Text = _focus ? "SALIR" : "FOCO";
        Ui.SetLinkColor(_tgFocus, _focus ? Ui.Accent : Ui.Fg2);
        SizeRows();
    }

    private Control BuildLeft()
    {
        var col = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };

        var grid = new TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 3, BackColor = Ui.Bg, Padding = new Padding(Ui.S(4), Ui.S(4), Ui.S(4), 0)
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(25)));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(25)));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(Ui.BoxButton("< ATRÁS", GoBack), 0, 0);
        grid.Controls.Add(Ui.BoxButton("ADEL. >", GoForward), 1, 0);
        grid.Controls.Add(Ui.BoxButton("RECARGAR", ReloadCurrent), 0, 1);
        grid.Controls.Add(Ui.BoxButton("INICIO", () => Navigate(Shared.Settings.Home)), 1, 1);
        var newTab = Ui.Link("+ NUEVA PESTAÑA", () => NewTab(null), Ui.Type(7.5f, FontStyle.Bold), Ui.Fg2, Padding.Empty);
        newTab.AutoSize = false;
        newTab.Dock = DockStyle.Fill;
        newTab.TextAlign = ContentAlignment.MiddleCenter;
        grid.Controls.Add(newTab, 0, 2);
        grid.SetColumnSpan(newTab, 2);
        var nav = Ui.Section("Navegación", grid, DockStyle.Top, Ui.S(18 + 4 + 50 + 20 + 1), out _);

        _tabList = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Ui.Bg,
            Padding = Padding.Empty
        };
        Ui.DarkScroll(_tabList);
        _tabList.Resize += (s, e) => SizeRows();
        var tabs = Ui.Section("Pestañas", _tabList, DockStyle.Fill, 0, out _lblTabsHeader);
        _tabsSection = tabs;

        _quick = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, WrapContents = true, BackColor = Ui.Bg, Padding = new Padding(Ui.S(4), Ui.S(4), Ui.S(2), 0)
        };
        var quick = Ui.Section("Acceso rápido", _quick, DockStyle.Bottom, Ui.S(18 + 4 + 2 * 38 + 4 + 1), out _);

        col.Controls.Add(tabs);
        col.Controls.Add(quick);
        col.Controls.Add(nav);
        return col;
    }

    private Control BuildCenter()
    {
        var col = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };

        var bar = new Panel
        {
            Dock = DockStyle.Top, Height = Ui.S(32), BackColor = Ui.Panel,
            Padding = new Padding(Ui.S(6), Ui.S(4), Ui.S(6), Ui.S(5))
        };
        Ui.BottomLine(bar);
        _bar = bar;

        var label = new Label
        {
            Dock = DockStyle.Left, Width = Ui.S(44), TextAlign = ContentAlignment.MiddleLeft,
            Font = Ui.Type(8, FontStyle.Bold), ForeColor = Ui.Fg2, Cursor = Cursors.Hand
        };
        label.MouseEnter += (s, e) => label.ForeColor = Ui.Accent;
        label.MouseLeave += (s, e) => label.ForeColor = Ui.Fg2;
        label.Click += (s, e) => ShowEngineMenu(label);
        _tips.SetToolTip(label, "Elegir buscador");
        _enginePicker = label;
        var go = Ui.BoxButton("IR", () => Navigate(_addr.Text));
        go.Dock = DockStyle.Right;
        go.Width = Ui.S(38);
        go.Margin = Padding.Empty;
        var spacer = new Panel { Dock = DockStyle.Right, Width = Ui.S(4), BackColor = Ui.Panel };

        _addr = new TextBox { Font = Ui.Mono(9.5f) };
        _omnibox = new OmniboxController(_addr, col, BuildOmniboxSuggestions, Navigate);
        _addr.Enter += (s, e) => BeginInvoke(new Action(_addr.SelectAll));

        _pipBtn = Ui.BoxButton("PIP", () => _ = TogglePip());
        _pipBtn.Dock = DockStyle.Right;
        _pipBtn.Width = Ui.S(38);
        _pipBtn.Margin = Padding.Empty;
        _tips.SetToolTip(_pipBtn, "Sacar el video a una ventana flotante (Ctrl+Alt+P)");
        var pipGap = new Panel { Dock = DockStyle.Right, Width = Ui.S(4), BackColor = Ui.Panel };

        bar.Controls.Add(Ui.InputBox(_addr));
        bar.Controls.Add(pipGap);
        bar.Controls.Add(_pipBtn);
        bar.Controls.Add(spacer);
        bar.Controls.Add(go);

        _menuBtn = Ui.BoxButton("", ShowMainMenu);
        _menuBtn.Dock = DockStyle.Right;
        _menuBtn.Width = Ui.S(38);
        _menuBtn.Margin = Padding.Empty;
        _menuBtn.Paint += (s, e) =>
        {
            int lw = Ui.S(14), lh = Math.Max(2, Ui.S(2)), gap = Ui.S(4);
            int x = (_menuBtn.Width - lw) / 2;
            int y0 = (_menuBtn.Height - (3 * lh + 2 * gap)) / 2;
            using var br = new SolidBrush(Ui.Fg);
            for (int k = 0; k < 3; k++) e.Graphics.FillRectangle(br, x, y0 + k * (lh + gap), lw, lh);
        };
        _tips.SetToolTip(_menuBtn, "Menú (Ctrl+3)");
        var menuGap = new Panel { Dock = DockStyle.Right, Width = Ui.S(4), BackColor = Ui.Panel };
        bar.Controls.Add(menuGap);
        bar.Controls.Add(_menuBtn);
        bar.Controls.Add(label);

        // V87 · Botones de navegación de la interfaz Clásica (atrás, adelante, recargar, inicio).
        _navClassic = new Panel { Dock = DockStyle.Left, Width = Ui.S(4 * 30 + 6), BackColor = Ui.Panel, Visible = false };
        void NavBtn(string glyph, string tip, Action action)
        {
            var b = Ui.BoxButton("", action);
            b.Dock = DockStyle.Left;
            b.Width = Ui.S(30);
            b.Margin = Padding.Empty;
            b.Font = ClassicIconFont;
            b.TextAlign = ContentAlignment.MiddleCenter;
            b.Padding = Padding.Empty;
            b.BackColor = Ui.Panel;
            b.FlatAppearance.BorderSize = 0;
            b.Paint += (s, e) =>
            {
                var rect = b.ClientRectangle;
                rect.Y -= Ui.S(2);
                TextRenderer.DrawText(e.Graphics, glyph, ClassicIconFont, rect, Ui.Fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            };
            _tips.SetToolTip(b, tip);
            _navClassic.Controls.Add(b);
        }
        // Los controles con Dock.Left se acomodan en orden inverso al de inserción.
        NavBtn("⌂", "Inicio", () => Navigate(Shared.Settings.Home));
        NavBtn("↻", "Recargar (F5)", ReloadCurrent);
        NavBtn("→", "Adelante", GoForward);
        NavBtn("←", "Atrás", GoBack);
        bar.Controls.Add(_navClassic);

        col.Controls.Add(_host);
        col.Controls.Add(bar);
        return col;
    }

    private Control BuildRight()
    {
        var col = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };

        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Ui.Bg };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var a1 = NavRow();
        a1.Controls.Add(Ui.Link("FAVORITO", AddFavorite, Ui.Type(7.5f, FontStyle.Bold), Ui.Fg, new Padding(0, Ui.S(2), 0, 0)));
        a1.Controls.Add(new Label { Text = "·", AutoSize = true, ForeColor = Ui.Dim, Font = Ui.Type(7.5f), Margin = new Padding(Ui.S(3), Ui.S(2), Ui.S(3), 0) });
        a1.Controls.Add(Ui.Link("COPIAR URL", CopyUrl, Ui.Type(7.5f, FontStyle.Bold), Ui.Fg, new Padding(0, Ui.S(2), 0, 0)));
        var a2 = NavRow();
        a2.Controls.Add(Ui.Link("CERRAR PESTAÑA", () => { if (_current != null) CloseTab(_current); },
            Ui.Type(7, FontStyle.Bold), Ui.Dim, Padding.Empty));
        actions.Controls.Add(a1, 0, 0);
        actions.Controls.Add(a2, 0, 1);

        var acts = Ui.Section("Acciones", actions, DockStyle.Top, Ui.S(18 + 4 + 36 + 1), out _);

        _search = new TextBox { Font = Ui.Mono(8.5f), PlaceholderText = "Buscar..." };
        _searchOmnibox = new OmniboxController(_search, col, BuildOmniboxSuggestions, q =>
        {
            if (string.IsNullOrWhiteSpace(q)) return;
            Navigate(q);
        });
        var searchPanel = new Panel { BackColor = Ui.Bg, Padding = new Padding(Ui.S(5), Ui.S(5), Ui.S(5), Ui.S(5)) };
        searchPanel.Controls.Add(Ui.InputBox(_search));
        var search = Ui.Section("Búsqueda", searchPanel, DockStyle.Top, Ui.S(18 + 5 + 22 + 5 + 1), out _);

        _btnProfile = Ui.BoxButton("AUTOMÁTICO  v", ShowProfileMenu);
        _btnProfile.Font = Ui.Mono(8, FontStyle.Bold);
        _btnProfile.BackColor = Color.FromArgb(60, 60, 60);
        _btnProfile.Margin = Padding.Empty;
        var profilePanel = new Panel { BackColor = Ui.Bg, Padding = new Padding(Ui.S(8), Ui.S(5), Ui.S(8), Ui.S(5)) };
        profilePanel.Controls.Add(_btnProfile);
        var profile = Ui.Section("Perfil", profilePanel, DockStyle.Top, Ui.S(18 + 5 + 24 + 5 + 1), out _);

        var status = new Panel { BackColor = Ui.Bg, Padding = new Padding(Ui.S(6), Ui.S(4), Ui.S(6), Ui.S(4)) };
        _lblFace = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(30), TextAlign = ContentAlignment.MiddleCenter,
            Font = Ui.Mono(12, FontStyle.Bold), ForeColor = Ui.Fg
        };
        _lblPhrase = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(32), TextAlign = ContentAlignment.TopCenter, Font = Ui.Mono(7.5f), ForeColor = Ui.Fg
        };
        _lblStats = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopLeft, Font = Ui.Mono(7.5f), ForeColor = Ui.Dim
        };
        var protonBar = new Panel { Dock = DockStyle.Bottom, Height = Ui.S(34), BackColor = Ui.Bg, Padding = new Padding(0, Ui.S(4), 0, 0) };
        var protonBtn = Ui.BoxButton("PROTON VPN", () => _ = OpenProtonDirect());
        protonBtn.Dock = DockStyle.Fill; protonBtn.Font = Ui.Type(7.5f, FontStyle.Bold);
        protonBar.Controls.Add(protonBtn);
        status.Controls.Add(_lblStats);
        status.Controls.Add(protonBar);
        status.Controls.Add(_lblPhrase);
        status.Controls.Add(_lblFace);
        var engine = Ui.Section("Estado del motor", status, DockStyle.Fill, 0, out _);

        col.Controls.Add(engine);
        col.Controls.Add(profile);
        col.Controls.Add(search);
        col.Controls.Add(acts);
        return col;
    }

    // ═════════════════════════ Ventana y atajos ═════════════════════════

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Ui.DarkTitle(Handle);
    }

    private readonly Point? _openAt;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int cmd);

    private Rectangle CenteredOn(Screen screen)
    {
        var area = screen.WorkingArea;
        int w = Math.Min(area.Width, Math.Max(MinimumSize.Width, area.Width * 3 / 4));
        int h = Math.Min(area.Height, Math.Max(MinimumSize.Height, area.Height * 3 / 4));
        return new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    /// <summary>Regla global: ninguna ventana normal de Zhaitos puede quedar fuera del área útil de un monitor.</summary>
    private static Rectangle ClampToWorkingArea(Rectangle bounds, Screen? preferred = null, int margin = 0)
    {
        Screen screen = preferred ?? Screen.FromRectangle(bounds);
        Rectangle wa = screen.WorkingArea;
        int m = Math.Max(0, margin);
        int maxW = Math.Max(1, wa.Width - m * 2), maxH = Math.Max(1, wa.Height - m * 2);
        int w = Math.Min(Math.Max(1, bounds.Width), maxW), h = Math.Min(Math.Max(1, bounds.Height), maxH);
        int x = Math.Max(wa.Left + m, Math.Min(bounds.X, wa.Right - m - w));
        int y = Math.Max(wa.Top + m, Math.Min(bounds.Y, wa.Bottom - m - h));
        return new Rectangle(x, y, w, h);
    }

    private void EnsureOnScreen()
    {
        if (_fullscreenTab != null || !IsHandleCreated || WindowState != FormWindowState.Normal || _restoreMaximizedAfterMinimize || IsZoomed(Handle)) return;
        Rectangle current = Bounds;
        Point center = new Point(current.Left + current.Width / 2, current.Top + current.Height / 2);
        Screen target = Screen.FromPoint(center);
        Rectangle safe = ClampToWorkingArea(current, target, 0);
        if (safe != current) Bounds = safe;
    }

    /// <summary>Enlace o archivo recibido desde Windows u otra copia del navegador: se abre en una pestaña nueva.</summary>
    internal static void OpenExternal(string? url)
    {
        var w = Shared.Windows.FirstOrDefault(x => !x._isPrivate && !x.IsDisposed);
        if (w == null)
        {
            new BrowserForm(isPrivate: false, initialUrl: url).Show();
            return;
        }
        w.BringToUser();
        if (!string.IsNullOrEmpty(url)) w.NewTab(url);
    }

    /// <summary>Muestra la ventana delante de todo y con el foco.</summary>
    internal void BringToUser()
    {
        if (!IsHandleCreated) return;
        if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9);
        EnsureOnScreen();
        TopMost = true;
        TopMost = false;
        Activate();
        SetForegroundWindow(Handle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_openAt is Point at)
        {
            Bounds = CenteredOn(Screen.FromPoint(at));
            WindowState = FormWindowState.Maximized;
            BringToUser();
        }
        else
        {
            EnsureOnScreen();
        }
        if (_isPrimary) { _ = UpdateShieldList(false); Updater.OnStartup(this); }
        SizeRows();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && _activeMenu != null) { CloseActiveMenu(); return true; }
        if (keyData == Keys.Escape && _find is { Visible: true }) { _find.CloseBar(); return true; }
        switch (keyData)
        {
            case Keys.Control | Keys.T: NewTab(null); return true;
            case Keys.Control | Keys.W: if (_current != null) CloseTab(_current); return true;
            case Keys.Control | Keys.L: _addr.Focus(); _addr.SelectAll(); return true;
            case Keys.Control | Keys.K: _addr.Focus(); _addr.SelectAll(); return true;
            case Keys.Control | Keys.Shift | Keys.B: OpenLibrary(); return true;
            case Keys.Control | Keys.Shift | Keys.E: new ExtensionManagerForm().ShowDialog(this); return true;
            case Keys.Control | Keys.Alt | Keys.P: _ = TogglePip(); return true;
            case Keys.Control | Keys.F: ShowFind(); return true;
            case Keys.F3: FindStep(1); return true;
            case Keys.Shift | Keys.F3: FindStep(-1); return true;
            case Keys.Control | Keys.P: PrintPage(); return true;
            case Keys.Control | Keys.J: DownloadCenter.ShowWindow(this); return true;
            case Keys.Control | Keys.Shift | Keys.T: ReopenClosedTab(); return true;
            case Keys.Control | Keys.Oemplus:
            case Keys.Control | Keys.Shift | Keys.Oemplus:
            case Keys.Control | Keys.Add: ZoomStep(1); return true;
            case Keys.Control | Keys.OemMinus:
            case Keys.Control | Keys.Subtract: ZoomStep(-1); return true;
            case Keys.Control | Keys.D0:
            case Keys.Control | Keys.NumPad0: ZoomReset(); return true;
            case Keys.Control | Keys.D: AddFavorite(); return true;
            case Keys.Control | Keys.H: ShowItems(Shared.History, "Historial", "history.json"); return true;
            case Keys.Control | Keys.Shift | Keys.N: new BrowserForm(true).Show(); return true;
            case Keys.F5:
            case Keys.Control | Keys.R: ReloadCurrent(); return true;
            case Keys.F11:
                if (_fullscreenTab != null) ExitVideoFullscreen();
                else { _focus = !_focus; ApplyChrome(); }
                return true;
            case Keys.Escape when _fullscreenTab != null: ExitVideoFullscreen(); return true;
            case Keys.Escape when _current is { Loading: true } && !(_find is { Visible: true } && _find.ContainsFocus):
                try { _current.View.CoreWebView2?.Stop(); } catch { }
                _current.Loading = false;
                UpdateView();
                Flash("Carga detenida");
                return true;
            case Keys.Control | Keys.D1: SetChrome(left: !Shared.Settings.ShowLeft); return true;
            case Keys.Control | Keys.D2: SetChrome(right: !Shared.Settings.ShowRight); return true;
            case Keys.Control | Keys.D3: ShowMainMenu(); return true;
            case Keys.Alt | Keys.Left: GoBack(); return true;
            case Keys.Alt | Keys.Right: GoForward(); return true;
            case Keys.Control | Keys.Tab: CycleTab(1); return true;
            case Keys.Control | Keys.Shift | Keys.Tab: CycleTab(-1); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized)
        {
            if (!_wasMinimized)
            {
                _restoreMaximizedAfterMinimize = _lastNonMinimizedMaximized;
                _wasMinimized = true;
            }
            return;
        }
        if (_wasMinimized)
        {
            _wasMinimized = false;
            bool shouldMax = _restoreMaximizedAfterMinimize;
            _restoreMaximizedAfterMinimize = false;
            if (shouldMax && WindowState == FormWindowState.Normal && IsHandleCreated)
            {
                _lastNonMinimizedMaximized = true;
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    if (WindowState == FormWindowState.Normal)
                        WindowState = FormWindowState.Maximized;
                    PerformLayout();
                    SizeRows();
                    Invalidate(true);
                }));
                return;
            }
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed) return;
                PerformLayout();
                SizeRows();
                Invalidate(true);
            }));
        }
        _lastNonMinimizedMaximized = WindowState == FormWindowState.Maximized || IsZoomed(Handle);
        if (_winMax != null) _winMax.Text = _lastNonMinimizedMaximized ? "❐" : "□";
        SizeRows();
    }

    private CoreWebView2? CurrentCore()
    {
        var view = _current?.View;
        if (view == null || view.IsDisposed) return null;
        try { return view.CoreWebView2; }
        catch { return null; }
    }

    private void ReloadCurrent()
    {
        var core = CurrentCore();
        if (core == null) return;
        try { core.Reload(); }
        catch (Exception ex) { Program.Log(ex); }
    }

    private void GoBack()
    {
        var core = CurrentCore();
        if (core == null) return;
        try { if (core.CanGoBack) core.GoBack(); }
        catch (Exception ex) { Program.Log(ex); }
    }

    private void GoForward()
    {
        var core = CurrentCore();
        if (core == null) return;
        try { if (core.CanGoForward) core.GoForward(); }
        catch (Exception ex) { Program.Log(ex); }
    }

    private void ShowShortcuts() => Info(
        "PESTAÑAS\n" +
        "Ctrl+T    nueva pestaña\n" +
        "Ctrl+W    cerrar pestaña\n" +
        "Ctrl+Tab  siguiente pestaña\n" +
        "Ctrl+Shift+T  reabrir pestaña cerrada\n" +
        "Clic central en pestaña: cerrar\n" +
        "Clic derecho en pestaña: fijar\n" +
        "\n" +
        "NAVEGACIÓN\n" +
        "Ctrl+L    barra de dirección\n" +
        "Ctrl+K    búsqueda\n" +
        "Alt+Izq / Alt+Der  atrás / adelante\n" +
        "Ctrl+F    buscar en la página (F3 / Mayús+F3: siguiente / anterior)\n" +
        "Ctrl +  /  Ctrl -  /  Ctrl 0    zoom del sitio (se recuerda)\n" +
        "\n" +
        "VENTANAS Y PANELES\n" +
        "Ctrl+Shift+N  ventana privada\n" +
        "Ctrl+3    abrir el menú principal (tres líneas)\n" +
        "Ctrl+1 / Ctrl+2  ocultar panel izq / der (interfaz Zhaitos)\n" +
        "F11       modo foco (solo la página)\n" +
        "\n" +
        "HERRAMIENTAS\n" +
        "Ctrl+D    añadir favorito\n" +
        "Ctrl+H    historial\n" +
        "Ctrl+J    descargas\n" +
        "Ctrl+P    imprimir\n" +
        "Ctrl+Alt+P  sacar el video (Picture-in-Picture)\n" +
        "RED (menú de tres líneas)  DNS protegido y Proton VPN",
        "Atajos de teclado", Ui.S(760), Ui.S(640));

    // ═════════════════════════ Pestañas ═════════════════════════

    internal async void NewTab(string? url, bool lazy = false, string? lazyTitle = null)
    {
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Ui.Bg };

        var row = new Panel
        {
            Height = Ui.S(24), Width = Math.Max(Ui.S(100), _tabList.ClientSize.Width - 1),
            BackColor = Ui.Line, Padding = new Padding(0, 0, 0, 1), Margin = Padding.Empty
        };
        var header = RowButton("Nueva pestaña", ContentAlignment.MiddleLeft);
        header.Dock = DockStyle.Fill;
        header.Padding = new Padding(Ui.S(6), 0, 0, 0);
        var close = RowButton("", ContentAlignment.MiddleCenter);
        close.Dock = DockStyle.Right;
        close.Width = Ui.S(22);
        close.Paint += (s, e) =>
        {
            var rect = close.ClientRectangle;
            if (UiClassic) rect.Y -= Ui.S(2);
            Color xColor = UiClassic && _current != null && _current.CloseButton == close ? Color.Black : Ui.Fg2;
            TextRenderer.DrawText(e.Graphics, "×", UiClassic ? ClassicCloseFont : Ui.Mono(8), rect, xColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        };
        row.Controls.Add(header);
        row.Controls.Add(close);

        var tab = new BrowserTab { View = view, Row = row, Header = header, CloseButton = close, IsLibrary = LibHost.IsLibraryUrl(url) };
        StyleTabRow(tab);
        if (lazy && url != null)
        {
            tab.LazyUrl = url;
            tab.Title = string.IsNullOrWhiteSpace(lazyTitle) ? url : lazyTitle;
        }
        view.ZoomFactorChanged += (s, e) => OnZoomChanged(tab);

        header.Click += (s, e) => SelectTab(tab);
        AttachDrag(tab, header);
        header.MouseUp += (s, e) => { if (e.Button == MouseButtons.Middle) CloseTab(tab); };
        close.Click += (s, e) => CloseTab(tab);

        var menu = PrepareMenu(Ui.Menu());
        var pin = new ToolStripMenuItem("Fijar (nunca suspender)") { ForeColor = Ui.Fg };
        pin.Click += (s, e) =>
        {
            tab.Pinned = !tab.Pinned;
            pin.Checked = tab.Pinned;
            UpdateHeader(tab);
        };
        menu.Items.Add(pin);
        var mute = new ToolStripMenuItem("Silenciar pestaña") { ForeColor = Ui.Fg };
        mute.Click += (s, e) =>
        {
            tab.Muted = !tab.Muted;
            mute.Checked = tab.Muted;
            try { if (tab.View.CoreWebView2 != null) tab.View.CoreWebView2.IsMuted = tab.Muted; } catch { }
            UpdateHeader(tab);
        };
        menu.Items.Add(mute);
        menu.Items.Add(Ui.MenuItem("Duplicar pestaña", () => NewTab(tab.LazyUrl ?? tab.View.CoreWebView2?.Source)));
        menu.Items.Add(Ui.MenuItem("Mover a ventana nueva", () => DetachTab(tab, null)));
        var toScreen = new ToolStripMenuItem("Mover a otra pantalla") { ForeColor = Ui.Fg };
        menu.Opening += (s, e) =>
        {
            toScreen.DropDownItems.Clear();
            var current = Screen.FromControl(this);
            int n = 0;
            foreach (var scr in Screen.AllScreens)
            {
                n++;
                if (scr.DeviceName == current.DeviceName) continue;
                var target = scr;
                var item = Ui.MenuItem($"Pantalla {n}  ({scr.Bounds.Width}×{scr.Bounds.Height})",
                    () => DetachTab(tab, new Point(target.WorkingArea.X + target.WorkingArea.Width / 2,
                                                   target.WorkingArea.Y + target.WorkingArea.Height / 2)));
                toScreen.DropDownItems.Add(item);
            }
            toScreen.Visible = toScreen.DropDownItems.Count > 0;
        };
        toScreen.DropDown.BackColor = Ui.Panel;
        menu.Items.Add(toScreen);
        menu.Items.Add(Ui.MenuItem("Cerrar pestaña", () => CloseTab(tab)));
        header.ContextMenuStrip = menu;

        _tabs.Add(tab);
        _host.Controls.Add(view);
        _tabList.Controls.Add(row);
        if (tab.LazyUrl != null)
        {
            // Pestaña restaurada: queda oculta y sin motor hasta que la selecciones (no gasta memoria).
            view.Visible = false;
            UpdateHeader(tab);
            RefreshTabs();
            return;
        }

        SelectTab(tab);
        _tabList.ScrollControlIntoView(row);
        await InitTab(tab, url);
    }

    /// <summary>Crea el motor web de una pestaña y carga su página. Las pestañas restauradas lo hacen al seleccionarlas.</summary>
    private async Task InitTab(BrowserTab tab, string? url)
    {
        if (tab.InitStarted) return;
        tab.InitStarted = true;
        var view = tab.View;
        try
        {
            var env = await EngineHost.GetAsync();
            if (IsDisposed || view.IsDisposed || tab.Lifetime.IsCancellationRequested) return;
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = _isPrivate ? "Privado" : "Principal";
            options.IsInPrivateModeEnabled = _isPrivate;
            await view.EnsureCoreWebView2Async(env, options);
            if (IsDisposed || view.IsDisposed || tab.Lifetime.IsCancellationRequested || view.CoreWebView2 == null) return;
            if (!_isPrivate) ExtensionManager.AttachProfile(view.CoreWebView2.Profile);
            Configure(tab);
            if (IsDisposed || view.IsDisposed || tab.Lifetime.IsCancellationRequested || view.CoreWebView2 == null) return;
            string target = tab.LazyUrl ?? url ?? Shared.Settings.Home;
            tab.LazyUrl = null;
            RendererBackend.Current.Navigate(view, Normalize(target));
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            if (!view.IsDisposed && !IsDisposed) Info("No se pudo iniciar el motor web (WebView2).\n\n" + ex.Message);
        }
    }

    private static Button RowButton(string text, ContentAlignment align)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, BackColor = Ui.Bg, ForeColor = Ui.Fg2, TextAlign = align,
            AutoEllipsis = true, Font = Ui.Mono(8), Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
            Margin = Padding.Empty
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Ui.Hover;
        return b;
    }

    private void SizeRows()
    {
        if (_sizing || _tabList == null || _strip == null) return;
        _sizing = true;
        try
        {
            _tabList.SuspendLayout();
            if (!UiClassic)
            {
                int w = Math.Max(Ui.S(100), _tabList.ClientSize.Width - 1);
                foreach (var t in _tabs) { t.Row.Width = w; t.Row.Height = Ui.S(24); }
            }
            else
            {
                int gap = Ui.S(4);
                int btnW = _newTabBtn.Width, btnH = _newTabBtn.Height;
                int stripW = Math.Max(0, _strip.ClientSize.Width - (_winControls?.Visible == true && _winControls.Parent == _strip ? _winControls.Width : 0));
                int stripH = _strip.ClientSize.Height >= Ui.S(20) ? _strip.ClientSize.Height : ClassicStripH;
                int n = Math.Max(1, _tabs.Count);
                int avail = Math.Max(Ui.S(100), stripW - btnW - gap * 2);
                int w = Math.Clamp(avail / n, Ui.S(56), Ui.S(220));
                bool overflow = (long)w * n > avail;
                _tabList.AutoScroll = overflow;
                int h = Math.Max(Ui.S(20), stripH - (overflow ? SystemInformation.HorizontalScrollBarHeight : 0));
                foreach (var t in _tabs) { t.Row.Width = w; t.Row.Height = h; }

                // Sin desbordar, el + queda pegado a la última pestaña; si no caben, queda fijo a la derecha.
                int listW = overflow ? avail : w * _tabs.Count;
                _tabList.SetBounds(0, 0, listW, stripH);
                int btnX = overflow ? Math.Max(0, stripW - btnW - gap) : listW + gap;
                _newTabBtn.SetBounds(btnX, Math.Max(0, (stripH - btnH) / 2), btnW, btnH);
                _newTabBtn.BringToFront();
            }
            _tabList.ResumeLayout();
        }
        finally
        {
            _sizing = false;
        }
    }

    /// <summary>V87 · Aspecto de la fila de una pestaña según la interfaz (lista vertical o tira horizontal).</summary>
    private void StyleTabRow(BrowserTab t)
    {
        bool c = UiClassic;
        t.Header.Font = c ? ClassicFont : Ui.Mono(8);
        t.CloseButton.Font = c ? ClassicCloseFont : Ui.Mono(8);
        t.CloseButton.Text = "";
        t.CloseButton.Width = Ui.S(c ? 26 : 22);
        t.CloseButton.TextAlign = ContentAlignment.MiddleCenter;
        t.CloseButton.Padding = Padding.Empty;
        t.CloseButton.Invalidate();
        t.Header.Padding = new Padding(Ui.S(c ? 8 : 6), 0, 0, 0);
        t.Row.Padding = c ? new Padding(0, 0, 1, 0) : new Padding(0, 0, 0, 1);
        t.Row.Margin = Padding.Empty;
    }

    /// <summary>
    /// V87 · Aplica la interfaz elegida: Zhaitos (paneles laterales y lista vertical de pestañas)
    /// o Clásica (pestañas arriba, botones de navegación junto a la barra de direcciones).
    /// </summary>
    internal void ApplyUiMode()
    {
        bool classic = UiClassic;
        _focus = false;
        SuspendLayout();
        if (_winControls != null)
        {
            Control target = classic ? _strip : _topBar;
            if (_winControls.Parent != target)
            {
                _winControls.Parent?.Controls.Remove(_winControls);
                target.Controls.Add(_winControls);
                _winControls.Dock = DockStyle.Right;
            }
            if (!classic)
            {
                // Diseño tipo navegador normal: los controles de ventana ocupan SIEMPRE
                // el extremo derecho. FOCO/DER/estado quedan inmediatamente a su izquierda.
                _winControls.SendToBack();
            }
            else _winControls.BringToFront();
            _winControls.Height = target.Height;
            _winControls.Width = Ui.S(138);
            foreach (Control c in _winControls.Controls) c.Width = Ui.S(46);
            _winControls.Visible = !_focus;
        }

        if (classic)
        {
            if (_tabList.Parent != _strip)
            {
                _tabList.FlowDirection = FlowDirection.LeftToRight;
                _strip.Controls.Add(_tabList);
                _tabList.Dock = DockStyle.None;
            }
            _tabList.BackColor = Ui.Panel;
        }
        else
        {
            if (_tabList.Parent != _tabsSection)
            {
                _tabList.AutoScroll = true;
                _tabList.FlowDirection = FlowDirection.TopDown;
                _tabsSection.Controls.Add(_tabList);
                _tabList.Dock = DockStyle.Fill;
                _tabsSection.Controls.SetChildIndex(_tabList, 0);
            }
            _tabList.BackColor = Ui.Bg;
        }

        foreach (var t in _tabs) StyleTabRow(t);

        _navClassic.Visible = classic;

        // En la interfaz Clásica la barra superior queda como una línea de estado (seguridad, avisos y Biblioteca).
        _lblView.Visible = !classic;
        _tgLeft.Visible = !classic;
        _tgRight.Visible = !classic;
        _tgFocus.Visible = !classic;
        _lblLock.Dock = classic ? DockStyle.Fill : DockStyle.Right;
        _lblLock.TextAlign = classic ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
        _lblLock.Padding = classic ? new Padding(Ui.S(8), 0, 0, 0) : new Padding(0, 0, Ui.S(8), 0);
        FitMetrics(classic);
        _lblLock.Font = classic ? ClassicStatusFont : Ui.Type(7.5f, FontStyle.Bold);
        _lblLock.AutoEllipsis = true;
        _enginePicker.Font = classic ? ClassicPickerFont : Ui.Type(8, FontStyle.Bold);
        _enginePicker.Width = Ui.S(classic ? 54 : 44);
        _enginePicker.TextAlign = classic ? ContentAlignment.MiddleCenter : ContentAlignment.MiddleLeft;
        UpdateEnginePicker();
        _addr.Font = classic ? ClassicAddrFont : Ui.Mono(9.5f);

        ResumeLayout(true);
        ApplyChrome();
        if (_tabs.Count > 0) RefreshTabs();
    }

    /// <summary>V93 · Ajusta la barra de direcciones y el botón + al tamaño del texto (Clásica) o restaura las medidas originales.</summary>
    private void FitMetrics(bool classic)
    {
        if (classic)
        {
            int boxH = ClassicAddrFont.Height + Ui.S(4) + 2;
            _bar.Padding = new Padding(Ui.S(6), Ui.S(3), Ui.S(6), Ui.S(4));
            _bar.Height = boxH + Ui.S(7);
            _newTabBtn.Height = Math.Max(Ui.S(16), ClassicStripH - Ui.S(4));
            _newTabBtn.Width = Ui.S(26);
        }
        else
        {
            _bar.Padding = new Padding(Ui.S(6), Ui.S(4), Ui.S(6), Ui.S(5));
            _bar.Height = Ui.S(32);
        }

        if (_addr.Parent is Panel inner)
        {
            if (!_addrFitHooked)
            {
                _addrFitHooked = true;
                inner.Resize += (s, e) => CenterAddrText();
            }
            CenterAddrText();
        }
    }

    /// <summary>V93 · Centra verticalmente el texto de la barra de direcciones dentro de su caja.</summary>
    private void CenterAddrText()
    {
        if (_addr.Parent is not Panel inner) return;
        int top = Ui.S(3);
        if (UiClassic)
            top = Math.Max(0, (inner.ClientSize.Height - _addr.PreferredHeight) / 2);
        var pad = new Padding(Ui.S(6), top, Ui.S(6), 0);
        if (inner.Padding != pad) inner.Padding = pad;
    }

    /// <summary>V87 · Cambia la interfaz en todas las ventanas abiertas y recuerda la elección.</summary>
    private void SetUiMode(string mode)
    {
        if (string.Equals(Shared.Settings.UiMode, mode, StringComparison.OrdinalIgnoreCase)) return;
        Shared.Settings.UiMode = mode;
        Store.Save("settings.json", Shared.Settings);
        foreach (var w in Shared.Windows.ToList()) w.ApplyUiMode();
        Flash(mode == "classic" ? "Interfaz Clásica activada" : "Interfaz Zhaitos activada");
    }

    private void SelectTab(BrowserTab tab)
    {
        if (_current != null && _current != tab) _current.LastActive = DateTime.UtcNow;
        _current = tab;

        foreach (var t in _tabs)
        {
            bool on = t == tab;
            t.View.Visible = on;
            foreach (var b in new[] { t.Header, t.CloseButton })
            {
                b.BackColor = on ? Ui.Accent : Ui.Bg;
                b.ForeColor = on ? Color.Black : (t.Suspended ? TabIdleDim : Ui.Fg2);
                b.FlatAppearance.MouseOverBackColor = on ? Ui.AccentDark : Ui.Hover;
            }
        }

        tab.View.BringToFront();
        tab.LastActive = DateTime.UtcNow;

        var c = tab.View.CoreWebView2;
        if (tab.LazyUrl != null && c == null) _ = InitTab(tab, null);
        string? shownUrl = tab.Discarded ? tab.LazyUrl : null;
        if (tab.Discarded) RestoreDiscarded(tab);
        if (c != null)
        {
            c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            if (tab.Suspended)
            {
                try { c.Resume(); } catch { }
            }
        }
        tab.Suspended = false;

        _omnibox?.SetBrowserText(DisplayUrl(shownUrl ?? c?.Source));
        RefreshTabs();
        UpdateLock();
        UpdateKeys();
        UpdateWindowTitle();
    }

    private void CycleTab(int step)
    {
        if (_current == null || _tabs.Count < 2) return;
        int i = (_tabs.IndexOf(_current) + step + _tabs.Count) % _tabs.Count;
        SelectTab(_tabs[i]);
    }

    /// <summary>
    /// Saca una pestaña a otra ventana. Si se suelta sobre otra ventana de Zhaitos (del mismo tipo) se añade ahí;
    /// si no, se abre una ventana nueva en la pantalla donde se soltó. La página se vuelve a cargar.
    /// </summary>
    // ───────────── Arrastrar pestañas ─────────────

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point p);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private TabGhost? _ghost;

    private void AttachDrag(BrowserTab tab, Control handle)
    {
        // Solo detecta la pulsación; el seguimiento lo hace DragLoop sondeando el ratón,
        // así no depende de que Windows siga enviando eventos a la pestaña.
        handle.MouseDown += (s, e) =>
        {
            if (e.Button != MouseButtons.Left || _drag != null) return;
            _drag = new DragState(tab, handle, Cursor.Position);
            _dragTimer.Start();
        };
    }

    private sealed class DragState
    {
        public DragState(BrowserTab tab, Control handle, Point start)
        {
            Tab = tab;
            Handle = handle;
            Start = start;
        }

        public BrowserTab Tab { get; }
        public Control Handle { get; }
        public Point Start { get; }
        public bool Active { get; set; }
        public bool Cancelled { get; set; }
    }

    private DragState? _drag;
    private System.Windows.Forms.Timer? _dragTimerField;

    private System.Windows.Forms.Timer _dragTimer
    {
        get
        {
            if (_dragTimerField == null)
            {
                _dragTimerField = new System.Windows.Forms.Timer { Interval = 16 };
                _dragTimerField.Tick += (s, e) => DragLoop();
            }
            return _dragTimerField;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static bool LeftButtonDown()
    {
        // Respeta el intercambio de botones (zurdos).
        int vk = SystemInformation.MouseButtonsSwapped ? 0x02 : 0x01;
        return (GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    private void DragLoop()
    {
        var d = _drag;
        if (d == null)
        {
            _dragTimer.Stop();
            return;
        }

        var p = Cursor.Position;

        if (d.Active && (GetAsyncKeyState(0x1B) & 0x8000) != 0) // Esc
            d.Cancelled = true;

        if (!LeftButtonDown() || d.Cancelled)
        {
            // Botón soltado (o cancelado): fin del arrastre.
            _dragTimer.Stop();
            _drag = null;
            bool wasActive = d.Active && !d.Cancelled;
            EndGhost(d);
            if (wasActive) BeginInvoke(new Action(() => Drop(d.Tab, p)));
            return;
        }

        if (!d.Active)
        {
            if (Math.Abs(p.X - d.Start.X) < Ui.S(8) && Math.Abs(p.Y - d.Start.Y) < Ui.S(8)) return;
            d.Active = true;
            try { d.Handle.Capture = false; } catch { }
            d.Handle.Cursor = Cursors.SizeAll;
            _ghost?.Dispose();
            _ghost = new TabGhost(d.Tab.Title);
        }

        _ghost?.MoveTo(p, DropHint(d.Tab, p));
    }

    private void EndGhost(DragState d)
    {
        try { d.Handle.Cursor = Cursors.Hand; } catch { }
        if (_ghost == null) return;
        try
        {
            _ghost.Hide();
            _ghost.Dispose();
        }
        catch
        {
        }
        _ghost = null;
    }

    private Rectangle TabListRect() =>
        _tabList.Visible && _tabList.IsHandleCreated ? _tabList.RectangleToScreen(_tabList.ClientRectangle) : Rectangle.Empty;

    /// <summary>Ventana de Zhaitos (del mismo tipo, normal o privada) que está bajo el cursor.</summary>
    private BrowserForm? FindWindowAt(Point p)
    {
        IntPtr root = GetAncestor(WindowFromPoint(p), 2);
        return Shared.Windows.FirstOrDefault(w => w != this && w._isPrivate == _isPrivate &&
                                                  w.IsHandleCreated && w.Handle == root);
    }

    private string DropHint(BrowserTab tab, Point p)
    {
        if (FindWindowAt(p) != null) return "Soltar: unir a esa ventana";
        if (TabListRect().Contains(p)) return _tabs.Count > 1 ? "Soltar: cambiar de posición" : "Arrastra fuera para separar";

        var screens = Screen.AllScreens;
        var target = Screen.FromPoint(p);
        bool sameScreen = target.DeviceName == Screen.FromControl(this).DeviceName;
        if (_tabs.Count == 1 && sameScreen) return "Única pestaña: llévala a otra pantalla";
        int n = Array.FindIndex(screens, x => x.DeviceName == target.DeviceName) + 1;
        return screens.Length > 1 ? $"Soltar: ventana nueva en pantalla {n}" : "Soltar: ventana nueva";
    }

    private void Drop(BrowserTab tab, Point p)
    {
        if (!_tabs.Contains(tab)) return;

        if (FindWindowAt(p) != null)
        {
            DetachTab(tab, p);
            return;
        }

        if (TabListRect().Contains(p))
        {
            ReorderTab(tab, p);
            return;
        }

        if (_tabs.Count == 1 && Screen.FromPoint(p).DeviceName == Screen.FromControl(this).DeviceName) return;
        DetachTab(tab, p);
    }

    private void ReorderTab(BrowserTab tab, Point screenPoint)
    {
        var pt = _tabList.PointToClient(screenPoint);
        bool horizontal = UiClassic;
        int index = 0;
        foreach (var t in _tabs)
        {
            if (t == tab) continue;
            if (horizontal ? pt.X > t.Row.Left + t.Row.Width / 2 : pt.Y > t.Row.Top + t.Row.Height / 2) index++;
        }

        int old = _tabs.IndexOf(tab);
        if (old == index) return;
        _tabs.RemoveAt(old);
        _tabs.Insert(index, tab);
        _tabList.Controls.SetChildIndex(tab.Row, index);
        RefreshTabs();
    }

    private void DetachTab(BrowserTab tab, Point? at)
    {
        string url = tab.LazyUrl ?? (tab.View.CoreWebView2?.Source is { Length: > 0 } src ? src : Shared.Settings.Home);

        var target = at is Point p ? FindWindowAt(p) : null;

        string where;
        if (target != null)
        {
            target.NewTab(url);
            target.BringToUser();
            where = "otra ventana";
        }
        else
        {
            if (_tabs.Count == 1 && at == null) return;
            var point = at ?? Cursor.Position;
            var form = new BrowserForm(_isPrivate, url, point);
            form.Show();
            form.BeginInvoke(new Action(form.BringToUser));
            int n = Array.FindIndex(Screen.AllScreens, x => x.DeviceName == Screen.FromPoint(point).DeviceName) + 1;
            where = Screen.AllScreens.Length > 1 ? $"pantalla {n}" : "una ventana nueva";
        }

        tab.Detached = true;
        if (_tabs.Count > 1) Flash("Pestaña movida a " + where);

        if (_tabs.Count == 1) Close();
        else CloseTab(tab);
    }

    private void CloseTab(BrowserTab tab)
    {
        if (_fullscreenTab == tab) SetVideoFullscreen(tab, false);
        int i = _tabs.IndexOf(tab);
        if (i < 0) return;

        if (_tabs.Count == 1)
        {
            if (_isPrivate) { Close(); return; }
            Navigate(Shared.Settings.Home);
            return;
        }

        if (!_isPrivate && !tab.IsLibrary && !tab.Detached)
            Extras.RememberClosed(tab.LazyUrl ?? tab.View.CoreWebView2?.Source, tab.Title);

        _tabs.RemoveAt(i);
        _tabList.Controls.Remove(tab.Row);
        _host.Controls.Remove(tab.View);
        try { tab.Lifetime.Cancel(); tab.Lifetime.Dispose(); } catch { }
        try { tab.Lib?.Dispose(); } catch (Exception ex) { Program.Log(ex); }
        try { tab.NavTimer?.Stop(); tab.NavTimer?.Dispose(); } catch (Exception ex) { Program.Log(ex); }
        try { tab.View.Dispose(); } catch { }
        tab.Row.Dispose();
        RefreshTrackingLevels();

        if (_current == tab) SelectTab(_tabs[Math.Min(i, _tabs.Count - 1)]);
        else RefreshTabs();
    }

    private void UpdateHeader(BrowserTab t)
    {
        if (t.Discarded && !string.IsNullOrWhiteSpace(t.DiscardedTitle)) t.Title = t.DiscardedTitle;
        string flags = (t.Pinned ? "[F] " : "") + (t.PipActive ? "[PiP] " : "") + (t.Muted ? "[M] " : t.Audio ? "♪ " : "") + (t.Discarded ? "zZ " : t.Suspended ? "zz " : "");
        t.Header.Text = $"{flags}{t.Title}";
        if (t != _current)
        {
            t.Header.ForeColor = t.Suspended ? TabIdleDim : Ui.Fg2;
            t.CloseButton.ForeColor = t.Header.ForeColor;
        }
        else if (UiClassic) t.CloseButton.ForeColor = Color.Black;
        t.CloseButton.Invalidate();
        _tips.SetToolTip(t.Header, t.Discarded ? t.Title + " (memoria liberada: se recarga al abrirla)" : t.Suspended ? t.Title + " (suspendida para ahorrar recursos)" : t.Title);
    }

    private void RefreshTabs()
    {
        foreach (var t in _tabs) UpdateHeader(t);
        _lblTabsHeader.Text = $"PESTAÑAS · {_tabs.Count}";
        if (UiClassic) SizeRows();
        UpdateView();
    }

    private void UpdateView()
    {
        string state = _current?.Loading == true ? "CARGANDO..." : "NAVEGANDO";
        _lblView.Text = $"{(_isPrivate ? "PRIVADA" : "VISTA")}  ·  {state}";
        bool active = _current?.PipActive == true;
        if (_pipBtn != null)
        {
            _pipBtn.BackColor = active ? Ui.AccentDark : Ui.Cell;
            _pipBtn.ForeColor = active ? Color.White : Ui.Fg;
            _pipBtn.Text = active ? "PIP•" : "PIP";
            _tips.SetToolTip(_pipBtn, active ? "Picture-in-Picture activo (Ctrl+Alt+P)" : "Sacar el video a una ventana flotante (Ctrl+Alt+P)");
        }
        ApplyChrome();
    }

    private void UpdateWindowTitle()
    {
        string title = _current?.Title ?? "";
        Text = (_isPrivate ? "[Privado] " : "") + (string.IsNullOrWhiteSpace(title) ? "" : title + " — ") + "Zhaitos Browser";
    }

    // ═════════════════════════ Acceso rápido (favoritos) ═════════════════════════

    internal void RebuildQuick()
    {
        _quick.SuspendLayout();
        foreach (var old in _quick.Controls.Cast<Control>().ToList()) old.Dispose();
        _quick.Controls.Clear();

        var favorites = Shared.Favorites.Take(8).ToList();
        if (favorites.Count == 0)
        {
            _quick.Controls.Add(new Label
            {
                AutoSize = true, ForeColor = Ui.Dim, Font = Ui.Mono(7.5f), BackColor = Ui.Bg,
                Text = "Vacío. Ctrl+D añade\nla página actual."
            });
        }

        foreach (var fav in favorites)
        {
            var tile = new Button
            {
                Width = Ui.S(34), Height = Ui.S(34), Margin = new Padding(Ui.S(2)), FlatStyle = FlatStyle.Flat,
                BackColor = Ui.Bg, ForeColor = Ui.Fg, Font = Ui.Type(8.5f, FontStyle.Bold), Text = Initials(fav.Url),
                UseVisualStyleBackColor = false, Cursor = Cursors.Hand
            };
            tile.FlatAppearance.BorderColor = Ui.Fg;
            tile.FlatAppearance.MouseOverBackColor = Ui.Hover;
            tile.FlatAppearance.MouseDownBackColor = Ui.AccentDark;
            _tips.SetToolTip(tile, fav.Title);
            tile.Click += (s, e) => Navigate(fav.Url);

            var menu = PrepareMenu(Ui.Menu());
            menu.Items.Add(Ui.MenuItem("Abrir en pestaña nueva", () => NewTab(fav.Url)));
            menu.Items.Add(Ui.MenuItem("Quitar de favoritos", () =>
            {
                Shared.Favorites.Remove(fav);
                Store.Save("favorites.json", Shared.Favorites);
                if (SupabaseSync.IsSignedIn)
                    Program.Observe(SupabaseSync.DeleteFavoriteRemoteAsync(fav.Url), "Eliminar favorito en Supabase");
                RefreshAllQuick();
            }));
            tile.ContextMenuStrip = menu;

            _quick.Controls.Add(tile);
        }
        _quick.ResumeLayout();
    }

    private static void RefreshAllQuick()
    {
        foreach (var w in Shared.Windows.ToList())
        {
            w.RebuildQuick();
            w.RefreshStartPages();
        }
    }

    internal void UpdateEnginePicker()
    {
        var en = StartPage.CurrentEngine();
        _enginePicker.Text = UiClassic ? $"{en.Tag} ▾" : $"[{en.Tag}] v";
        _addr.PlaceholderText = $"Buscar con {en.Name} o escribir una dirección";
    }

    private void ShowEngineMenu(Control anchor)
    {
        var menu = PrepareMenu(Ui.Menu());
        var head = new ToolStripLabel("BUSCAR CON:") { ForeColor = Ui.Dim, Font = Ui.Type(7.5f, FontStyle.Bold) };
        menu.Items.Add(head);
        string currentId = StartPage.CurrentEngineId();

        foreach (var en in StartPage.Engines)
        {
            var engine = en;
            menu.Items.Add(Ui.MenuItem($"[{engine.Tag}]  {engine.Name}", () =>
            {
                StartPage.TrySetEngine(engine.Id);
                foreach (var w in Shared.Windows.ToList())
                {
                    w.UpdateEnginePicker();
                    w.RefreshStartPages();
                }

                string q = _addr.Text.Trim();
                if (q.Length > 0 && !StartPage.IsStartPage(_current?.View.CoreWebView2?.Source) &&
                    q != _current?.View.CoreWebView2?.Source)
                    Navigate(q);
                else
                    _addr.Focus();
            }, engine.Id == currentId));
        }

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Ui.MenuItem("Biblioteca", OpenLibrary));
        menu.Items.Add(Ui.MenuItem("Favoritos", ShowFavorites));
        var hist = Ui.MenuItem("Historial", () => ShowItems(Shared.History, "Historial", "history.json"));
        hist.ShortcutKeyDisplayString = "Ctrl+H";
        menu.Items.Add(hist);
        var tabs = Ui.MenuItem("Nueva pestaña", () => NewTab(null));
        tabs.ShortcutKeyDisplayString = "Ctrl+T";
        menu.Items.Add(tabs);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Ui.MenuItem("Rendimiento", ShowPerformance));

        menu.Show(anchor, new Point(0, anchor.Height + Ui.S(4)));
    }

    internal void RefreshStartPages()
    {
        foreach (var t in _tabs)
        {
            var c = t.View.CoreWebView2;
            if (c != null && !t.Suspended && StartPage.IsStartPage(c.Source))
                _ = c.ExecuteScriptAsync(StartPage.DataScript(_isPrivate));
        }
    }

    private static string DisplayUrl(string? source) =>
        StartPage.IsStartPage(source) || LibHost.IsLibraryUrl(source) ? "" : source ?? "";

    private static string Initials(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "?";
        string host = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
        string letters = new(host.Where(char.IsLetterOrDigit).Take(2).ToArray());
        return letters.Length == 0 ? "?" : letters.ToUpperInvariant();
    }

    // ═════════════════════════ Seguridad por pestaña ═════════════════════════

    private void Configure(BrowserTab tab)
    {
        var c = tab.View.CoreWebView2;
        var s = c.Settings;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.AreDevToolsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsReputationCheckingRequired = true;

        try
        {
            c.SetVirtualHostNameToFolderMapping(StartPage.Host, StartPage.Folder,
                CoreWebView2HostResourceAccessKind.DenyCors);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }

        try
        {
            c.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
        RefreshTrackingLevels();

        // V100: Zhaitos gestiona sus propios atajos (incluido Ctrl+F).
        // Desactivar los aceleradores nativos evita que WebView2 abra su buscador Chromium.
        // ProcessCmdKey mantiene Ctrl+F/F3/Shift+F3, Ctrl+R, zoom, imprimir, etc.
        c.Settings.AreBrowserAcceleratorKeysEnabled = false;

        // Todas las peticiones pasan por el escudo (anuncios, rastreo, telemetría) y llevan Sec-GPC.
        c.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);

        c.WebResourceRequested += (o, e) => OnResource(tab, e);
        c.PermissionRequested += (o, e) => OnPermission(tab, e);
        c.NewWindowRequested += (o, e) =>
        {
            e.Handled = true;
            if (!Shield.AllowedScheme(e.Uri)) return;
            if (ListBlocksPopup(tab, e.Uri)) { BlockPopup(tab, e.Uri); return; }
            if (AllowPopup(tab, e.Uri)) NewTab(e.Uri);
            else BlockPopup(tab, e.Uri);
        };
        c.WebMessageReceived += (o, e) => OnLinkMessage(tab, e);
        c.DOMContentLoaded += (o, e) =>
        {
            DisarmWatchdog(tab);
            if (tab.Loading)
            {
                tab.Loading = false;
                if (tab == _current) UpdateView();
            }
            _ = ApplyCosmetics(tab);
        };
        c.NavigationStarting += (o, e) => OnNavigationStarting(tab, e);
        c.NavigationCompleted += (o, e) => OnNavigationCompleted(tab, e);
        c.DocumentTitleChanged += (o, e) =>
        {
            if (tab.Discarded || (c.Source ?? "").StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            string newTitle = string.IsNullOrWhiteSpace(c.DocumentTitle) ? c.Source : c.DocumentTitle;
            if (string.IsNullOrWhiteSpace(newTitle) || newTitle.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            tab.Title = newTitle;
            UpdateHeader(tab);
            if (tab == _current) UpdateWindowTitle();
        };
        c.ContentLoading += (o, e) =>
        {
            // La respuesta principal ya llegó: la petición no está atascada.
            DisarmWatchdog(tab);
            tab.WatchRetried = false;
            tab.SafeNav = false;
        };
        c.SourceChanged += (o, e) =>
        {
            if (!e.IsNewDocument)
            {
                // Cambio dentro de la misma página (YouTube, Twitch...): no hay carga que vigilar.
                DisarmWatchdog(tab);
                if (tab.Loading)
                {
                    tab.Loading = false;
                    if (tab == _current) UpdateView();
                }
            }
            if (tab != _current || tab.Discarded) return;
            if (!_addr.Focused) _omnibox?.SetBrowserText(DisplayUrl(c.Source));
            UpdateLock();
        };
        c.DownloadStarting += (o, e) => OnDownload(e);
        tab.View.MouseDown += (o, e) => CloseNativeDownloadFlyout(c);
        tab.View.GotFocus += (o, e) => CloseNativeDownloadFlyout(c);
        c.NavigationStarting += (o, e) => CloseNativeDownloadFlyout(c);
        c.WebMessageReceived += (o, e) => OnWebMessage(e);
        c.ContainsFullScreenElementChanged += (o, e) =>
        {
            if (tab == _current || !c.ContainsFullScreenElement) SetVideoFullscreen(tab, c.ContainsFullScreenElement);
        };
        c.ProcessFailed += (o, e) =>
        {
            Program.Log(new InvalidOperationException("WebView2 ProcessFailed: " + e.ProcessFailedKind));
            tab.Loading = false;
            bool recoverable = e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited ||
                               e.ProcessFailedKind == CoreWebView2ProcessFailedKind.FrameRenderProcessExited;
            if (recoverable && DateTime.UtcNow - tab.LastProcessRecovery > TimeSpan.FromSeconds(30))
            {
                tab.LastProcessRecovery = DateTime.UtcNow;
                tab.Title = "Recuperando pestaña…";
                try { c.Reload(); } catch (Exception ex) { Program.Log(ex); }
            }
            else tab.Title = "Error del motor — pulsa Recargar";
            UpdateHeader(tab);
            UpdateView();
        };

        _ = c.AddScriptToExecuteOnDocumentCreatedAsync(FormScript);
        _ = c.AddScriptToExecuteOnDocumentCreatedAsync(ClickGuardScript);
        _ = c.AddScriptToExecuteOnDocumentCreatedAsync(DialogGuardScript);
        _ = c.AddScriptToExecuteOnDocumentCreatedAsync(PrivacyScript);
        _ = AddGuard(tab);
        _ = AddYouTube(tab);
        _ = AddDetector(tab);
        if (tab.IsLibrary)
        {
            try { LibHost.Attach(this, tab); }
            catch (Exception ex) { Program.Log(ex); Info("No se pudo abrir la Biblioteca:\n\n" + ex.Message); }
        }
        _ = Guard.PrepareProfileAsync(c);
        _ = c.AddScriptToExecuteOnDocumentCreatedAsync(LinkScript);
        _ = c.AddScriptToExecuteOnDocumentCreatedAsync(MenuDismissScript);
        _ = c.AddScriptToExecuteOnDocumentCreatedAsync(ShortcutScript);
        _ = c.AddScriptToExecuteOnDocumentCreatedAsync(Pip.Script);
        c.WebMessageReceived += (o, e) => OnPipMessage(tab, e);
        c.ContextMenuRequested += (o, e) => OnVideoContextMenu(tab, e);
        c.NavigationStarting += (o, e) =>
        {
            // Al cambiar de página, Chromium cierra el PiP: la pestaña vuelve a poder suspenderse.
            if (!tab.PipActive) return;
            tab.PipActive = false;
            UpdateHeader(tab);
            if (tab == _current) UpdateView();
        };
        c.ServerCertificateErrorDetected += (o, e) => OnCertError(tab, e);
        c.IsDocumentPlayingAudioChanged += (o, e) =>
        {
            tab.Audio = c.IsDocumentPlayingAudio;
            UpdateHeader(tab);
        };
        if (tab.Muted) c.IsMuted = true;

        if (!_isPrivate && !Extras.StartupChecked)
        {
            Extras.StartupChecked = true;
            _ = c.ClearServerCertificateErrorActionsAsync();
            if (Shared.Settings.ClearOnExit)
            {
                if (File.Exists(Extras.PendingFile)) _ = ClearLeftovers(c);
                else Extras.SetPending(true);
            }
        }
    }

    // ═════════════════════════ Picture-in-Picture ═════════════════════════

    // ═════════════════════════ Diagnóstico de carga ═════════════════════════

    private bool _diagBusy;
    private string _scriptTrace = "sin datos";

    private static string Ms(System.Diagnostics.Stopwatch sw) => sw.ElapsedMilliseconds + " ms";

    /// <summary>
    /// Mide lo mismo DOS veces para separar "falla el navegador" de "falla la red": 1) lo que ve el motor al cargar la página
    /// (también si está atascada en la pestaña de inicio) y 2) una prueba directa de Windows (DNS, conexión y HTTPS) fuera del motor.
    /// Solo lee y mide; no cambia ningún ajuste.
    /// </summary>
    private async Task LoadDiagnostic()
    {
        var tab = _current;
        var c = tab?.View.CoreWebView2;
        if (tab == null || c == null || _diagBusy) return;

        string? src = c.Source;
        Uri? target = null;
        bool real = !StartPage.IsStartPage(src) && !LibHost.IsLibraryUrl(src) &&
                    Uri.TryCreate(src, UriKind.Absolute, out target);
        if (!real)
        {
            // Atascada: la pestaña sigue mostrando el inicio, pero hay una navegación pendiente.
            target = tab.NavUri;
            if (target == null || (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps))
            {
                Info("Escribe primero la dirección que no carga (por ejemplo twitch.tv) y, mientras esté en \"CARGANDO...\", " +
                     "vuelve a elegir esta opción.");
                return;
            }
        }

        _diagBusy = true;
        string host = target!.Host;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var docs = new List<string>();
        var hostOf = new Dictionary<string, string>();
        var typeOf = new Dictionary<string, string>();
        var finished = new HashSet<string>();
        var fails = new Dictionary<string, int>();
        int total = 0;

        var rSent = c.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent");
        var rResp = c.GetDevToolsProtocolEventReceiver("Network.responseReceived");
        var rFail = c.GetDevToolsProtocolEventReceiver("Network.loadingFailed");
        var rDone = c.GetDevToolsProtocolEventReceiver("Network.loadingFinished");

        EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> onSent = (s, e) =>
        {
            try
            {
                using var d = JsonDocument.Parse(e.ParameterObjectAsJson);
                string id = d.RootElement.GetProperty("requestId").GetString() ?? "";
                string url = d.RootElement.GetProperty("request").GetProperty("url").GetString() ?? "";
                string type = d.RootElement.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
                if (hostOf.Count < 5000 && Uri.TryCreate(url, UriKind.Absolute, out var u) &&
                    (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                {
                    if (!hostOf.ContainsKey(id)) total++;
                    hostOf[id] = u.Host;
                    typeOf[id] = type;
                    finished.Remove(id);
                    if (type == "Document" && docs.Count < 8)
                        docs.Add($"  +{clock.ElapsedMilliseconds,5} ms  pide  {u.Scheme}://{u.Host}{(u.AbsolutePath.Length > 40 ? u.AbsolutePath[..40] + "…" : u.AbsolutePath)}");
                }
            }
            catch
            {
            }
        };
        EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> onResp = (s, e) =>
        {
            try
            {
                using var d = JsonDocument.Parse(e.ParameterObjectAsJson);
                string type = d.RootElement.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
                if (type != "Document" || docs.Count >= 8) return;
                var r = d.RootElement.GetProperty("response");
                string url = r.TryGetProperty("url", out var uu) ? uu.GetString() ?? "" : "";
                int status = r.TryGetProperty("status", out var st) ? st.GetInt32() : 0;
                string proto = r.TryGetProperty("protocol", out var pr) ? pr.GetString() ?? "" : "";
                string ip = r.TryGetProperty("remoteIPAddress", out var ia) ? ia.GetString() ?? "" : "";
                string h = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "";
                docs.Add($"  +{clock.ElapsedMilliseconds,5} ms  RESPUESTA {status}  {proto}  {h}  ({ip})");
            }
            catch
            {
            }
        };
        EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> onFail = (s, e) =>
        {
            try
            {
                using var d = JsonDocument.Parse(e.ParameterObjectAsJson);
                string id = d.RootElement.GetProperty("requestId").GetString() ?? "";
                string err = d.RootElement.TryGetProperty("errorText", out var et) ? et.GetString() ?? "" : "";
                finished.Add(id);
                if (err == "net::ERR_ABORTED" || !hostOf.TryGetValue(id, out var h)) return;
                if (typeOf.TryGetValue(id, out var ty) && ty == "Document" && docs.Count < 8)
                    docs.Add($"  +{clock.ElapsedMilliseconds,5} ms  FALLÓ  {h}  {err}");
                string key = h + "   " + err;
                fails[key] = fails.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            catch
            {
            }
        };
        EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> onDone = (s, e) =>
        {
            try
            {
                using var d = JsonDocument.Parse(e.ParameterObjectAsJson);
                finished.Add(d.RootElement.GetProperty("requestId").GetString() ?? "");
            }
            catch
            {
            }
        };

        // Prueba directa fuera del motor: corre en paralelo mientras el motor carga la página.
        var direct = Task.Run(() => DirectProbe(host));

        string level = "?";
        string navStatus = "";
        bool engineLoaded = false;
        try
        {
            Flash("Diagnóstico: observando 20 s…");
            await c.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            rSent.DevToolsProtocolEventReceived += onSent;
            rResp.DevToolsProtocolEventReceived += onResp;
            rFail.DevToolsProtocolEventReceived += onFail;
            rDone.DevToolsProtocolEventReceived += onDone;

            var tcs = new TaskCompletionSource<CoreWebView2WebErrorStatus>();
            EventHandler<CoreWebView2NavigationCompletedEventArgs> onNav = (s, e) => tcs.TrySetResult(e.IsSuccess ? CoreWebView2WebErrorStatus.Unknown : e.WebErrorStatus);
            EventHandler<CoreWebView2NavigationCompletedEventArgs> onNavOk = (s, e) => { if (e.IsSuccess) engineLoaded = true; };
            c.NavigationCompleted += onNav;
            c.NavigationCompleted += onNavOk;
            try
            {
                if (real) c.Reload(); else c.Navigate(target.AbsoluteUri);
                await Task.WhenAny(tcs.Task, Task.Delay(20000));
                if (tcs.Task.IsCompleted) navStatus = engineLoaded ? "terminó bien" : "terminó con error: " + tcs.Task.Result;
                else navStatus = "NO terminó en 20 s";
            }
            finally
            {
                c.NavigationCompleted -= onNav;
                c.NavigationCompleted -= onNavOk;
            }
            level = c.Profile.PreferredTrackingPreventionLevel.ToString();
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            _diagBusy = false;
            return;
        }
        finally
        {
            try
            {
                rSent.DevToolsProtocolEventReceived -= onSent;
                rResp.DevToolsProtocolEventReceived -= onResp;
                rFail.DevToolsProtocolEventReceived -= onFail;
                rDone.DevToolsProtocolEventReceived -= onDone;
                await c.CallDevToolsProtocolMethodAsync("Network.disable", "{}");
            }
            catch
            {
            }
        }

        string directReport;
        bool directOk;
        try
        {
            var r = await direct;
            directReport = r.Report;
            directOk = r.Ok;
        }
        catch (Exception ex)
        {
            directReport = "  error en la prueba directa: " + ex.Message;
            directOk = false;
        }
        _diagBusy = false;

        var pending = hostOf.Where(kv => !finished.Contains(kv.Key)).GroupBy(kv => kv.Value)
            .Select(g => (Host: g.Key, N: g.Count())).OrderByDescending(x => x.N).ToList();
        int pendingTotal = pending.Sum(x => x.N);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Página: {target.AbsoluteUri}   ({(real ? "recargada" : "navegación atascada, reintentada")})");
        sb.AppendLine($"Navegación en el motor: {navStatus}");
        sb.AppendLine();
        sb.AppendLine("DOCUMENTOS EN EL MOTOR:");
        if (docs.Count == 0) sb.AppendLine("  el motor no llegó ni a enviar la petición principal");
        foreach (string d in docs) sb.AppendLine(d);
        sb.AppendLine($"  peticiones: {total} · fallidas: {fails.Values.Sum()} · sin terminar: {pendingTotal}");
        foreach (var kv in fails.OrderByDescending(x => x.Value).Take(5)) sb.AppendLine($"    {kv.Value,3} ×  {kv.Key}");
        foreach (var p in pending.Take(4)) sb.AppendLine($"    sin terminar: {p.N} ×  {p.Host}");
        sb.AppendLine();
        sb.AppendLine("PRUEBA DIRECTA DE WINDOWS (fuera del navegador):");
        sb.AppendLine(directReport);
        sb.AppendLine();
        sb.AppendLine($"Escudo aquí: {(IsShieldOff(host) ? "desactivado" : "activo")} · scriptlets: {_scriptTrace} · rastreo: {level}");
        sb.AppendLine($"DNS protegido: {Net.DnsStatus}");
        sb.AppendLine($"Vigilante de carga: {_watchTrace}");
        sb.AppendLine();
        bool noResponse = !docs.Any(x => x.Contains("RESPUESTA"));
        if (!directOk && noResponse)
            sb.AppendLine("LECTURA: tampoco llega Windows por su cuenta. El problema está en la red / el DNS / el proveedor, no en el navegador.");
        else if (directOk && noResponse)
            sb.AppendLine("LECTURA: Windows sí llega pero el motor no recibe respuesta. El problema está dentro del navegador.");
        else if (navStatus.StartsWith("NO terminó", StringComparison.Ordinal))
            sb.AppendLine("LECTURA: la página responde pero se queda cargando recursos. Mira los \"sin terminar\" de arriba.");
        else
            sb.AppendLine("LECTURA: esta vez cargó bien.");

        string report = sb.ToString();
        try { Clipboard.SetText(report); } catch { }
        Info(report + "\n(Copiado al portapapeles: pégamelo tal cual.)", "Diagnóstico de carga", Ui.S(1100), Ui.S(780));
    }

    /// <summary>DNS del sistema, DNS cifrado, conexión TCP al puerto 443 y una petición HTTPS, cada una con tiempo límite.</summary>
    private static async Task<(bool Ok, string Report)> DirectProbe(string host)
    {
        var lines = new List<string>();
        bool ok = false;

        System.Net.IPAddress[] sysIps = Array.Empty<System.Net.IPAddress>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var t = System.Net.Dns.GetHostAddressesAsync(host);
            if (await Task.WhenAny(t, Task.Delay(6000)) == t)
            {
                sysIps = await t;
                lines.Add($"  DNS del sistema:  {Ms(sw)}  {string.Join(", ", sysIps.Take(3))}");
            }
            else lines.Add("  DNS del sistema:  SIN RESPUESTA en 6 s");
        }
        catch (Exception ex)
        {
            lines.Add($"  DNS del sistema:  ERROR {ex.GetType().Name}");
        }

        System.Net.IPAddress[] dohIps = Array.Empty<System.Net.IPAddress>();
        sw.Restart();
        try
        {
            using var cts = new CancellationTokenSource(6000);
            dohIps = await Net.ResolveAsync(host, cts.Token);
            lines.Add($"  DNS cifrado:      {Ms(sw)}  {string.Join(", ", dohIps.Take(3))}");
        }
        catch (Exception ex)
        {
            lines.Add($"  DNS cifrado:      ERROR {ex.GetType().Name} tras {Ms(sw)}");
        }

        var ip = sysIps.Concat(dohIps).FirstOrDefault(x => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                 ?? sysIps.Concat(dohIps).FirstOrDefault();
        if (ip == null)
        {
            lines.Add("  Conexión :443:    no probada (no hay dirección)");
        }
        else
        {
            sw.Restart();
            try
            {
                using var sock = new System.Net.Sockets.TcpClient(ip.AddressFamily);
                var t = sock.ConnectAsync(ip, 443);
                if (await Task.WhenAny(t, Task.Delay(6000)) == t)
                {
                    await t;
                    lines.Add($"  Conexión :443:    {Ms(sw)}  a {ip}");
                }
                else lines.Add($"  Conexión :443:    SIN RESPUESTA en 6 s  a {ip}");
            }
            catch (Exception ex)
            {
                lines.Add($"  Conexión :443:    ERROR {ex.GetType().Name} a {ip}");
            }
        }

        sw.Restart();
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(8) })
            { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36");
            using var resp = await http.GetAsync("https://" + host + "/", HttpCompletionOption.ResponseHeadersRead);
            lines.Add($"  HTTPS completo:   {Ms(sw)}  código {(int)resp.StatusCode}");
            ok = true;
        }
        catch (Exception ex)
        {
            var inner = ex.InnerException?.GetType().Name;
            lines.Add($"  HTTPS completo:   FALLA tras {Ms(sw)}  {ex.GetType().Name}{(inner != null ? " / " + inner : "")}");
        }

        return (ok, string.Join("\n", lines));
    }

    // ═════════════════════════ Vigilante de carga ═════════════════════════

    private string _watchTrace = "sin incidencias";

    private static bool SameHostLoose(Uri a, Uri b) =>
        string.Equals(a.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? a.Host[4..] : a.Host,
                      b.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? b.Host[4..] : b.Host,
                      StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Se arma al empezar cada navegación principal y se desarma en cuanto la página empieza a mostrarse.
    /// Solo existe mientras algo está cargando: en reposo no hay temporizador activo.
    /// </summary>
    private void ArmWatchdog(BrowserTab tab, string uri)
    {
        tab.NavTarget = uri;
        if (tab.NavTimer == null)
        {
            var t = new System.Windows.Forms.Timer { Interval = 12000 };
            t.Tick += (s, e) =>
            {
                t.Stop();
                OnNavStuck(tab);
            };
            tab.NavTimer = t;
        }
        tab.NavTimer.Stop();
        tab.NavTimer.Start();
    }

    private static void DisarmWatchdog(BrowserTab tab)
    {
        try { tab.NavTimer?.Stop(); } catch { }
    }

    /// <summary>
    /// Pasaron 12 s desde que empezó la navegación sin que la página se confirmara.
    /// 1) Si el motor ya está en la página, solo se quita el aviso "CARGANDO...".
    /// 2) Si sigue en la página anterior, la petición está atascada: se reintenta UNA vez en modo seguro
    ///    (sin la preparación de listas en la petición principal). 3) Si el reintento tampoco responde, se avisa y se deja esperar.
    /// </summary>
    private void OnNavStuck(BrowserTab tab)
    {
        try
        {
            var c = CoreOf(tab);
            if (c == null || !tab.Loading) return;
            if (!Uri.TryCreate(tab.NavTarget, UriKind.Absolute, out var target)) return;

            if (Uri.TryCreate(c.Source, UriKind.Absolute, out var cur) && SameHostLoose(cur, target))
            {
                tab.Loading = false;
                _watchTrace = $"{target.Host}: ya estaba mostrada; se quitó el aviso de carga";
                if (tab == _current) UpdateView();
                return;
            }

            if (!tab.WatchRetried)
            {
                tab.WatchRetried = true;
                tab.SafeNav = true;
                _watchTrace = $"{target.Host}: sin respuesta en 12 s; reintentado en modo seguro";
                Program.Log(new TimeoutException("Navegación atascada a " + target.AbsoluteUri + "; se reintenta en modo seguro."));
                if (tab == _current) Flash("Sin respuesta · reintentando…");
                c.Navigate(target.AbsoluteUri);
                return;
            }

            tab.SafeNav = false;
            _watchTrace = $"{target.Host}: sigue sin responder tras el reintento";
            if (tab == _current) Flash("Sigue sin responder · Esc detiene · AJUSTES → Diagnosticar");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    private async Task RegisterScriptletsAsync(BrowserTab tab, string host, AdEngine? engine)
    {
        if (tab.ScriptletBusy) return;
        tab.ScriptletBusy = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var c = CoreOf(tab);
            if (c == null) return;

            string key = host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
            if (engine != null && tab.ScriptletId != null && tab.ScriptletHost == key)
            {
                _scriptTrace = $"{host}: ya registrados";
                return;
            }

            if (tab.ScriptletId != null)
            {
                c.RemoveScriptToExecuteOnDocumentCreated(tab.ScriptletId);
                tab.ScriptletId = null;
                tab.ScriptletHost = null;
            }

            string? js = engine?.ScriptletScript(host);
            if (js == null)
            {
                _scriptTrace = $"{host}: ninguno aplicable";
                return;
            }

            var add = c.AddScriptToExecuteOnDocumentCreatedAsync(js);
            if (await Task.WhenAny(add, Task.Delay(1500)) == add)
            {
                tab.ScriptletId = await add;
                tab.ScriptletHost = key;
                _scriptTrace = $"{host}: {sw.ElapsedMilliseconds} ms";
            }
            else
            {
                _scriptTrace = $"{host}: tardó más de 1,5 s (no se esperó)";
                _ = add.ContinueWith(t =>
                {
                    if (t.Status != TaskStatus.RanToCompletion) return;
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (tab.ScriptletId == null) { tab.ScriptletId = t.Result; tab.ScriptletHost = key; }
                        }));
                    }
                    catch { }
                });
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
        finally
        {
            tab.ScriptletBusy = false;
        }
    }

    // ═════════════════════════ Prevención de rastreo por compatibilidad ═════════════════════════

    private static CoreWebView2? CoreOf(BrowserTab t)
    {
        try { return t.View.IsDisposed ? null : t.View.CoreWebView2; }
        catch { return null; }
    }

    private static string? HostOf(BrowserTab t)
    {
        try
        {
            if (t.NavUri != null) return t.NavUri.Host;
            return Uri.TryCreate(CoreOf(t)?.Source, UriKind.Absolute, out var u) ? u.Host : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Estricta por defecto. Pasa a equilibrada mientras haya una pestaña abierta en un sitio que la necesita
    /// (Twitch y los que añadas desde el Escudo). Es un ajuste de todo el perfil, por eso se evalúa entre todas las ventanas.
    /// </summary>
    private static bool _trackLogged;

    internal static void RefreshTrackingLevels(BrowserTab? overrideTab = null, string? overrideHost = null)
    {
        foreach (bool priv in new[] { false, true })
        {
            try
            {
                var tabs = Shared.Windows.ToList()
                    .Where(w => !w.IsDisposed && w._isPrivate == priv)
                    .SelectMany(w => w._tabs.ToList())
                    .Where(t => CoreOf(t) != null)
                    .ToList();
                if (tabs.Count == 0) continue;

                bool relax = tabs.Any(t => Compat.NeedsRelaxedTracking(t == overrideTab ? overrideHost : HostOf(t)));
                var want = relax ? CoreWebView2TrackingPreventionLevel.Balanced : CoreWebView2TrackingPreventionLevel.Strict;
                var profile = CoreOf(tabs[0])!.Profile;
                if (profile.PreferredTrackingPreventionLevel != want)
                {
                    profile.PreferredTrackingPreventionLevel = want;
                    var now = profile.PreferredTrackingPreventionLevel;
                    if (now != want && !_trackLogged)
                    {
                        _trackLogged = true;
                        Program.Log(new InvalidOperationException($"Rastreo: se pidió {want} y el motor responde {now}."));
                    }
                }
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
        }
    }

    private void OnPipMessage(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (!e.WebMessageAsJson.Contains("\"zb-pip\"", StringComparison.Ordinal)) return;
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("kind", out var k) || k.GetString() != "zb-pip") return;
            bool on = root.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;
            if (tab.PipActive == on) return;
            tab.PipActive = on;
            UpdateHeader(tab);
        }
        catch
        {
        }
    }

    private void OnVideoContextMenu(BrowserTab tab, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        try
        {
            if (e.ContextMenuTarget.Kind != CoreWebView2ContextMenuTargetKind.Video) return;
            var item = tab.View.CoreWebView2.Environment.CreateContextMenuItem(
                tab.PipActive ? "Devolver video a la página" : "Sacar video (Picture-in-Picture)",
                null, CoreWebView2ContextMenuItemKind.Command);
            var where = e.Location;
            item.CustomItemSelected += (s, a) => BeginInvoke(new Action(() => _ = TogglePip(tab, where)));
            e.MenuItems.Insert(0, item);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    /// <summary>
    /// Saca el video de la pestaña activa a una ventana flotante (o lo devuelve si ya estaba fuera).
    /// Se ejecuta con gesto de usuario simulado por DevTools: Chromium lo exige para abrir PiP.
    /// </summary>
    internal async Task TogglePip(BrowserTab? tab = null, Point? at = null)
    {
        tab ??= _current;
        var c = tab?.View.CoreWebView2;
        if (tab == null || c == null) return;
        if (StartPage.IsStartPage(c.Source))
        {
            Flash("No hay ningún video en esta página");
            return;
        }

        double x = -1, y = -1;
        if (at is Point p)
        {
            double k = Math.Max(0.1, tab.View.DeviceDpi / 96.0 * tab.View.ZoomFactor);
            x = p.X / k;
            y = p.Y / k;
        }

        try
        {
            string args = JsonSerializer.Serialize(new
            {
                expression = Pip.Call(tab.PipActive, x, y),
                awaitPromise = true,
                returnByValue = true,
                userGesture = true
            });
            string json = await c.CallDevToolsProtocolMethodAsync("Runtime.evaluate", args);
            var (outcome, detail) = Pip.Parse(json);
            switch (outcome)
            {
                case Pip.Outcome.Opened:
                    tab.PipActive = true;
                    UpdateHeader(tab);
                    if (tab == _current) UpdateView();
                    break;
                case Pip.Outcome.Closed:
                    tab.PipActive = false;
                    UpdateHeader(tab);
                    if (tab == _current) UpdateView();
                    break;
                case Pip.Outcome.NoVideo:
                    Info("No encontré ningún video en esta página.\n\n" +
                         "Si el video está dentro de un reproductor incrustado, pasa el mouse sobre él " +
                         "y pulsa el botón SACAR VIDEO que aparece en la esquina.");
                    break;
                case Pip.Outcome.Unsupported:
                    Info("Esta página o este motor no permite Picture-in-Picture.\n\n" +
                         "Actualiza el WebView2 Runtime de Microsoft Edge si el problema continúa.");
                    break;
                default:
                    Info("No se pudo abrir Picture-in-Picture en este video.\n\n" +
                         (string.IsNullOrWhiteSpace(detail) ? "" : "Detalle: " + detail + "\n\n") +
                         "Algunos sitios lo bloquean en sus reproductores. Prueba con el botón SACAR VIDEO " +
                         "sobre el propio video.");
                    break;
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Flash("Picture-in-Picture no disponible");
        }
    }

    // ═════════════════════════ Buscar en la página (Ctrl+F) ═════════════════════════

    private FindBar? _find;

    private void ShowFind()
    {
        if (_current?.View.CoreWebView2 == null) return;
        if (_find == null)
        {
            _find = new FindBar(() => _current?.View.CoreWebView2, () => _current?.View.Focus());
            _center.Controls.Add(_find);
        }
        _find.Open();
    }

    private void FindStep(int step)
    {
        if (_find is { Visible: true }) _find.Step(step);
        else ShowFind();
    }

    // ═════════════════════════ Zoom recordado por sitio ═════════════════════════

    private static readonly double[] ZoomSteps =
        { 0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0 };

    private void ZoomStep(int dir)
    {
        var tab = _current;
        if (tab?.View.CoreWebView2 == null) return;
        double cur = tab.View.ZoomFactor;
        double next = dir > 0
            ? ZoomSteps.FirstOrDefault(z => z > cur + 0.005, ZoomSteps[^1])
            : ZoomSteps.LastOrDefault(z => z < cur - 0.005, ZoomSteps[0]);
        try { tab.View.ZoomFactor = next; } catch { }
    }

    private void ZoomReset()
    {
        var tab = _current;
        if (tab?.View.CoreWebView2 == null) return;
        double cur = tab.View.ZoomFactor;
        try { tab.View.ZoomFactor = 1.0; } catch { }
        if (Math.Abs(cur - 1.0) < 0.001 || tab.ZoomHost == null) Flash("ZOOM 100%");
    }

    private void ApplyZoom(BrowserTab tab, string? host)
    {
        tab.ZoomHost = host;
        double z = host == null ? 1.0 : Extras.GetZoom(host);
        try
        {
            if (Math.Abs(tab.View.ZoomFactor - z) > 0.001) tab.View.ZoomFactor = z;
        }
        catch
        {
        }
    }

    private void OnZoomChanged(BrowserTab tab)
    {
        if (tab.ZoomHost == null || _isPrivate) return;
        double z = tab.View.ZoomFactor;
        if (!Extras.SetZoom(tab.ZoomHost, z)) return;
        if (tab == _current) Flash($"ZOOM {Math.Round(z * 100)}%  ·  {tab.ZoomHost}");
    }

    // ═════════════════════════ Pestañas cerradas ═════════════════════════

    private void ReopenClosedTab()
    {
        var it = Extras.PopClosed();
        if (it == null)
        {
            Flash("No hay pestañas cerradas");
            return;
        }
        NewTab(it.Url);
        Flash("Pestaña reabierta");
    }

    // ═════════════════════════ Imprimir y PDF ═════════════════════════

    private void PrintPage()
    {
        var c = _current?.View.CoreWebView2;
        if (c == null) return;
        try
        {
            c.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("No se pudo abrir la ventana de impresión:\n\n" + ex.Message);
        }
    }

    private async Task SavePdf()
    {
        var tab = _current;
        var c = tab?.View.CoreWebView2;
        if (tab == null || c == null) return;
        if (StartPage.IsStartPage(c.Source))
        {
            Flash("No hay nada que guardar");
            return;
        }

        using var dlg = new SaveFileDialog
        {
            Title = "Guardar página como PDF", Filter = "PDF (*.pdf)|*.pdf", DefaultExt = "pdf",
            FileName = Extras.SafeFileName(tab.Title) + ".pdf", OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            bool ok = await c.PrintToPdfAsync(dlg.FileName, c.Environment.CreatePrintSettings());
            Flash(ok ? "PDF guardado" : "No se pudo guardar el PDF");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("No se pudo guardar el PDF:\n\n" + ex.Message);
        }
    }

    // ═════════════════════════ Certificados no válidos ═════════════════════════

    private void OnCertError(BrowserTab tab, CoreWebView2ServerCertificateErrorDetectedEventArgs e)
    {
        if (!Uri.TryCreate(e.RequestUri, UriKind.Absolute, out var u))
        {
            e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            return;
        }
        if (Extras.CertAllowed(u.Host))
        {
            e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
            return;
        }

        // Por defecto se bloquea. Solo se pregunta si es la página principal (no recursos sueltos).
        e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        bool main = tab.NavUri != null && string.Equals(tab.NavUri.Host, u.Host, StringComparison.OrdinalIgnoreCase);
        if (!main || !Extras.ShouldPromptCert(u.Host)) return;

        string host = u.Host;
        string target = tab.NavUri!.AbsoluteUri;
        string reason = Extras.CertReason(e.ErrorStatus);
        BeginInvoke(new Action(() =>
        {
            int r = Ask("Certificado no válido",
                $"{host} no pudo demostrar que es quien dice ser:\n{reason}.\n\n" +
                "Si continúas, alguien podría leer o cambiar lo que envías y recibes. " +
                "No escribas contraseñas ni datos de pago en este sitio.",
                "Volver", "Continuar de todos modos");
            if (r != 1) return;
            Extras.AllowCert(host);
            tab.View.CoreWebView2?.Navigate(target);
        }));
    }

    // ═════════════════════════ Limpieza al cerrar ═════════════════════════

    private bool _exitClearDone;

    private async Task ClearOnExitAsync(CoreWebView2 core)
    {
        try
        {
            Hide();
            await Task.WhenAny(core.Profile.ClearBrowsingDataAsync(), Task.Delay(8000));
            Shared.History.Clear();
            Store.Save("history.json", Shared.History);
            Extras.SetPending(false);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
        finally
        {
            BeginInvoke(new Action(Close));
        }
    }

    private async Task ClearLeftovers(CoreWebView2 c)
    {
        try
        {
            await c.Profile.ClearBrowsingDataAsync();
            Shared.History.Clear();
            Store.Save("history.json", Shared.History);
            Extras.SetPending(true);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    private List<Item> CollectRestorableTabs()
    {
        var items = new List<Item>();
        foreach (var t in _tabs)
        {
            string? url = t.LazyUrl ?? t.View.CoreWebView2?.Source;
            if (!Extras.IsRestorable(url)) continue;
            items.Add(new Item { Title = t.Title, Url = url! });
        }
        return items;
    }

    private void SaveSession()
    {
        if (_isPrivate || !Shared.Settings.RestoreSession) return;
        Extras.SaveSession(CollectRestorableTabs());
    }

    // ═════════════════════════ Menú principal (tres líneas) ═════════════════════════

    private ContextMenuStrip PrepareMenu(ContextMenuStrip menu)
    {
        menu.AutoClose = true;
        menu.Opened += (s, e) =>
        {
            if (_activeMenu != null && _activeMenu != menu && !_activeMenu.IsDisposed) _activeMenu.Close();
            _activeMenu = menu;
        };
        menu.Closed += (s, e) => { if (_activeMenu == menu) _activeMenu = null; };
        menu.Disposed += (s, e) => { if (_activeMenu == menu) _activeMenu = null; };
        return menu;
    }

    private void CloseActiveMenu()
    {
        if (_activeMenu == null) return;
        var m = _activeMenu; _activeMenu = null;
        try { if (!m.IsDisposed) m.Close(); } catch (Exception ex) { Program.Log(ex); }
    }

    private ExtensionPopupForm? _protonPopup;

    /// <summary>V136: el botón PROTON VPN abre directamente la extensión (sin pasar por Zhaitos Add-ons).
    /// Si ya está abierta, la trae al frente; si Proton no está disponible, recurre a Add-ons como respaldo.</summary>
    private async Task OpenProtonDirect()
    {
        try
        {
            if (_protonPopup is { IsDisposed: false })
            {
                if (_protonPopup.WindowState == FormWindowState.Minimized) _protonPopup.WindowState = FormWindowState.Normal;
                _protonPopup.Activate();
                return;
            }
            await ExtensionRuntime.EnsureProfileAsync(this);
            var proton = await ExtensionManager.EnsureProtonAsync();
            if (proton == null)
            {
                Flash("Proton VPN no está instalada · abriendo Add-ons");
                new ExtensionManagerForm(true).ShowDialog(this);
                return;
            }
            if (!proton.IsEnabled) await proton.EnableAsync(true);
            _protonPopup = ExtensionPopupForm.Open(this, proton);
            _protonPopup.FormClosed += (_, _) => _protonPopup = null;
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Flash("No se pudo abrir Proton VPN · abriendo Add-ons");
            new ExtensionManagerForm(true).ShowDialog(this);
        }
    }

    /// <summary>V135: rellena el submenú con las extensiones activas del perfil Principal.</summary>
    private async Task FillExtensionMenu(ToolStripMenuItem extMenu)
    {
        try
        {
            if (!ExtensionManager.IsReady) return;
            var all = await ExtensionManager.ListAsync();
            var active = all.Where(x => x.IsEnabled).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (active.Count == 0) return;
            extMenu.DropDownItems.Add(new ToolStripSeparator());
            foreach (var ext in active)
            {
                var live = ExtensionRuntime.LastProbe(ext.Id);
                string mark = live == null ? "" : ExtensionRuntime.Verdict(ExtensionHost.Inspect(ext), live).Level switch
                {
                    ExtensionCompatibility.Compatible => "  ✓",
                    ExtensionCompatibility.Incompatible => "  ✗",
                    _ => "  △"
                };
                var current = ext;
                extMenu.DropDownItems.Add(Ui.MenuItem(current.Name + mark, () => ExtensionPopupForm.Open(this, current)));
            }
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    private void ShowMainMenu()
    {
        var menu = PrepareMenu(Ui.Menu());
        void Add(string text, Action action, string? keys = null)
        {
            var item = Ui.MenuItem(text, action);
            if (keys != null) item.ShortcutKeyDisplayString = keys;
            menu.Items.Add(item);
        }
        Add("Nueva pestaña", () => NewTab(null), "Ctrl+T");
        Add("Nueva ventana privada", () => new BrowserForm(true).Show(), "Ctrl+Shift+N");
        Add("Añadir a favoritos", AddFavorite, "Ctrl+D");
        Add("Copiar dirección", CopyUrl);
        Add("Buscar en la página", ShowFind, "Ctrl+F");
        Add("Biblioteca", OpenLibrary, "Ctrl+Shift+B");
        // V135: submenú tipo "barra de extensiones" de Chrome: cada extensión abre su popup junto al cursor.
        var extMenu = new ToolStripMenuItem("Extensiones") { ForeColor = Ui.Fg, DropDownDirection = ToolStripDropDownDirection.Left, ShortcutKeyDisplayString = "Ctrl+Shift+E" };
        extMenu.DropDown.Renderer = menu.Renderer; extMenu.DropDown.BackColor = Ui.Panel; extMenu.DropDown.ForeColor = Ui.Fg; extMenu.DropDown.Font = menu.Font;
        extMenu.DropDownItems.Add(Ui.MenuItem("Administrar extensiones y VPN", () => new ExtensionManagerForm().ShowDialog(this)));
        _ = FillExtensionMenu(extMenu);
        menu.Items.Add(extMenu);
        Add("Red", () => NetworkDialog.Show(this));
        Add("Escudo", ShowShield);

        // Ajustes es un submenu real: no se intenta abrir otro ContextMenuStrip mientras se cierra este.
        var settings = new ToolStripMenuItem("Ajustes") { ForeColor = Ui.Fg, DropDownDirection = ToolStripDropDownDirection.Left };
        settings.DropDown.Renderer = menu.Renderer; settings.DropDown.BackColor = Ui.Panel; settings.DropDown.ForeColor = Ui.Fg; settings.DropDown.Font = menu.Font;
        FillMoreItems(settings.DropDown);
        menu.Items.Add(settings);

        // El cambio de interfaz siempre está accesible desde el menú principal.
        var interfaces = new ToolStripMenuItem("Interfaz del navegador") { ForeColor = Ui.Fg, DropDownDirection = ToolStripDropDownDirection.Left };
        interfaces.DropDown.Renderer = menu.Renderer; interfaces.DropDown.BackColor = Ui.Panel; interfaces.DropDown.ForeColor = Ui.Fg; interfaces.DropDown.Font = menu.Font;
        interfaces.DropDownItems.Add(Ui.MenuItem("Zhaitos (paneles laterales)", () => SetUiMode("zhaitos"), !UiClassic));
        interfaces.DropDownItems.Add(Ui.MenuItem("Clásica (pestañas arriba)", () => SetUiMode("classic"), UiClassic));
        menu.Items.Add(interfaces);

        // El panel Zhaitos ya incluye Perfil. En Clásica se añade al menú.
        if (UiClassic)
        {
            var profiles = new ToolStripMenuItem("Perfil de rendimiento") { ForeColor = Ui.Fg, DropDownDirection = ToolStripDropDownDirection.Left };
            profiles.DropDown.Renderer = menu.Renderer; profiles.DropDown.BackColor = Ui.Panel; profiles.DropDown.ForeColor = Ui.Fg;
            profiles.DropDownItems.Add(Ui.MenuItem("Automático", () => SetProfile(null), Shared.Engine.Manual == null));
            for (int pp = (int)PerfProfile.UltraLigero; pp <= (int)PerfProfile.AltoRendimiento; pp++)
            {
                var profile = (PerfProfile)pp;
                profiles.DropDownItems.Add(Ui.MenuItem(AdaptiveEngine.Name(profile), () => SetProfile(profile), Shared.Engine.Manual == profile));
            }
            menu.Items.Add(profiles);
        }
        Add(_focus ? "Salir del modo foco" : "Modo foco (solo la página)", () => { _focus = !_focus; ApplyChrome(); }, "F11");
        menu.Show(_menuBtn, new Point(_menuBtn.Width, _menuBtn.Height), ToolStripDropDownDirection.BelowLeft);
    }

    // V98 · Navegación inferior recuperada.
    private Control BuildBottomBar()
    {
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Ui.Panel, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(Ui.S(4), Ui.S(3), Ui.S(4), Ui.S(3)) };
        for (int i = 0; i < 4; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        void AddBottom(string text, Action action, int col)
        {
            var b = Ui.BoxButton(text, action); b.Dock = DockStyle.Fill; b.Margin = new Padding(Ui.S(2), 0, Ui.S(2), 0); b.Font = Ui.Type(8f, FontStyle.Bold); bar.Controls.Add(b, col, 0);
        }
        AddBottom("⚙  AJUSTES", ShowSettingsMenu, 0);
        AddBottom("📚  BIBLIOTECA", OpenLibrary, 1);
        AddBottom("🌐  RED", () => NetworkDialog.Show(this), 2);
        AddBottom("🛡  ESCUDO", ShowShield, 3);
        return bar;
    }

    private void ShowSettingsMenu()
    {
        var menu = PrepareMenu(Ui.Menu());
        FillMoreItems(menu);
        menu.Show(Cursor.Position);
    }

    // ═════════════════════════ Menú AJUSTES ═════════════════════════

    private void FillMoreItems(ToolStripDropDown menu)
    {
        bool classic = UiClassic;
        void Primary(string text, Action action, string? keys = null) { var i = Ui.MenuItem(text, action); if (keys != null) i.ShortcutKeyDisplayString = keys; menu.Items.Add(i); }
        Primary("Favoritos", ShowFavorites);
        Primary("Historial", () => ShowItems(Shared.History, "Historial", "history.json"), "Ctrl+H");
        Primary(_keysText, ShowVault);
        Primary("Cuenta y sincronización…", () => SyncDialog.Show(this, CollectRestorableTabs, RefreshAllQuick));
        Primary("Rendimiento", ShowPerformance);
        Primary("Limpiar datos…", ClearData);
        Primary("Importar desde otro navegador…", ShowImport);
        Primary("Atajos de teclado", ShowShortcuts);
        menu.Items.Add(new ToolStripSeparator());
        var uiMenu = new ToolStripMenuItem("Interfaz del navegador") { ForeColor = Ui.Fg, DropDownDirection = ToolStripDropDownDirection.Left };
        uiMenu.DropDown.Renderer = menu.Renderer;
        uiMenu.DropDown.BackColor = Ui.Panel;
        uiMenu.DropDown.ForeColor = Ui.Fg;
        uiMenu.DropDown.Font = menu.Font;
        uiMenu.DropDownItems.Add(Ui.MenuItem("Zhaitos (paneles laterales)", () => SetUiMode("zhaitos"), !classic));
        uiMenu.DropDownItems.Add(Ui.MenuItem("Clásica (pestañas arriba)", () => SetUiMode("classic"), classic));
        menu.Items.Add(uiMenu);
        menu.Items.Add(new ToolStripSeparator());

        void Add(string text, Action action, string? keys = null, bool isChecked = false)
        {
            var item = Ui.MenuItem(text, action, isChecked);
            if (keys != null) item.ShortcutKeyDisplayString = keys;
            menu.Items.Add(item);
        }

        Add("Buscar en la página", ShowFind, "Ctrl+F");
        Add("Imprimir…", PrintPage, "Ctrl+P");
        Add("Guardar página como PDF…", () => Program.Observe(SavePdf(), "Guardar PDF"));
        Add("Descargas", () => DownloadCenter.ShowWindow(this), "Ctrl+J");
        Add("Reabrir pestaña cerrada", ReopenClosedTab, "Ctrl+Shift+T");
        Add("Restablecer zoom del sitio", ZoomReset, "Ctrl+0");
        Add("Diagnosticar una página que no carga…", () => Program.Observe(LoadDiagnostic(), "Diagnóstico de página"));
        Add("Diagnóstico de estabilidad de Zhaitos…", ShowStabilityDiagnostic);
        Add("Escudo de descargas…", () => ShieldDialog.Show(this));
        Add("Buscar actualizaciones…", () => Program.Observe(Updater.CheckAsync(this, true), "Buscar actualizaciones"));
        Add("Configurar actualizaciones…", () => Updater.Configure(this));
        menu.Items.Add(new ToolStripSeparator());
        Add(DefaultBrowser.IsDefault() ? "✓ Zhaitos es el navegador predeterminado" : "Hacer Zhaitos navegador predeterminado…", () =>
        {
            if (DefaultBrowser.IsDefault()) { Flash("Zhaitos ya es el navegador predeterminado"); return; }
            if (!DefaultBrowser.IsRegistered())
                Ask("Navegador predeterminado", "Zhaitos no aparece registrado en Windows. Ejecuta nuevamente el instalador V96 y vuelve a intentarlo.", "Aceptar");
            else
            {
                Ask("Navegador predeterminado", "Windows protege esta elección y requiere tu confirmación. Se abrirá Aplicaciones predeterminadas directamente en Zhaitos Browser. Pulsa «Establecer como predeterminado».", "Abrir configuración");
                DefaultBrowser.OpenSettings();
            }
        });
        Add("Abrir Aplicaciones predeterminadas de Windows", DefaultBrowser.OpenSettings);
        menu.Items.Add(new ToolStripSeparator());
        Add("Permisos de sitios…", ShowPermissions);
        Add("Exportar bóveda cifrada…", () => ExportVault());
        Add("Importar bóveda cifrada…", () => ImportVault());
        menu.Items.Add(new ToolStripSeparator());
        Add("Limpiar cookies, caché e historial al cerrar", ToggleClearOnExit, null, Shared.Settings.ClearOnExit);
        Add("Restaurar las pestañas al abrir", ToggleRestoreSession, null, Shared.Settings.RestoreSession);
        Add("Recortar el Referer entre sitios", ToggleReferer, null, Shared.Settings.TrimReferer);

    }

    private void ToggleClearOnExit()
    {
        bool on = !Shared.Settings.ClearOnExit;
        if (on && Ask("Limpiar al cerrar",
                "Al cerrar el navegador se borrarán cookies, caché, almacenamiento de sitios e historial.\n\n" +
                "Tendrás que volver a iniciar sesión en tus sitios. La bóveda, los favoritos y la Biblioteca no se tocan.",
                "Activar", "Cancelar") != 0)
            return;
        Shared.Settings.ClearOnExit = on;
        Store.Save("settings.json", Shared.Settings);
        Extras.SetPending(on);
        Flash(on ? "Limpieza al cerrar activada" : "Limpieza al cerrar desactivada");
    }

    private void ToggleRestoreSession()
    {
        Shared.Settings.RestoreSession = !Shared.Settings.RestoreSession;
        Store.Save("settings.json", Shared.Settings);
        Flash(Shared.Settings.RestoreSession ? "Se restaurarán las pestañas" : "No se restaurarán las pestañas");
    }

    private void ToggleReferer()
    {
        Shared.Settings.TrimReferer = !Shared.Settings.TrimReferer;
        Store.Save("settings.json", Shared.Settings);
        Flash(Shared.Settings.TrimReferer ? "Referer recortado entre sitios" : "Referer sin recortar");
    }

    // ═════════════════════════ Permisos de sitios ═════════════════════════

    /// <summary>Quita el permiso de cámara y micrófono de las pestañas que lo tienen (recarga esas pestañas).</summary>
    internal int RevokeGrants()
    {
        int n = 0;
        foreach (var t in _tabs)
        {
            if (!t.MediaGranted) continue;
            t.MediaGranted = false;
            try { t.View.CoreWebView2?.Reload(); } catch { }
            n++;
        }
        return n;
    }

    private void ShowPermissions()
    {
        using var f = Ui.DarkForm("Permisos de sitios", Ui.S(820), Ui.S(520));
        var list = Ui.DarkList();
        var keys = new List<string?>();

        void Fill()
        {
            list.Items.Clear();
            keys.Clear();
            foreach (var b in Shared.Settings.PermissionBlocked.ToList())
            {
                var parts = b.Split('|');
                list.Items.Add($"[BLOQUEADO SIEMPRE]  {parts[0]} · {(parts.Length > 1 ? parts[1] : "")}");
                keys.Add(b);
            }
            foreach (var ev in Extras.PermLog)
            {
                list.Items.Add($"{ev.Time:HH:mm:ss}  {ev.Site} · {ev.What} · {ev.Result}");
                keys.Add(null);
            }
            if (list.Items.Count == 0)
            {
                list.Items.Add("Sin actividad de permisos en esta sesión.");
                keys.Add(null);
            }
        }
        Fill();

        var note = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(52), ForeColor = Ui.Dim, Font = Ui.Mono(9),
            Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(12), 0),
            Text = "Cámara, micrófono, ubicación y portapapeles se piden cada vez y valen solo por esa visita. " +
                   "Aquí ves lo ocurrido en esta sesión y los sitios que bloqueaste para siempre."
        };

        var row = Ui.ButtonRow();
        row.Controls.Add(Ui.DialogButton("Quitar bloqueo", () =>
        {
            int i = list.SelectedIndex;
            if (i < 0 || i >= keys.Count || keys[i] == null) return;
            Shared.Settings.PermissionBlocked.Remove(keys[i]!);
            Store.Save("settings.json", Shared.Settings);
            Fill();
        }, primary: true));
        row.Controls.Add(Ui.DialogButton("Revocar activos", () =>
        {
            int n = 0;
            foreach (var w in Shared.Windows.ToList()) n += w.RevokeGrants();
            Flash(n == 0 ? "No había permisos activos" : $"Permisos revocados en {n} pestaña(s)");
        }));
        row.Controls.Add(Ui.DialogButton("Cerrar", () => f.Close()));

        f.Controls.Add(list);
        f.Controls.Add(note);
        f.Controls.Add(Ui.DialogHeader("Permisos de sitios"));
        f.Controls.Add(row);
        f.ShowDialog(this);
    }

    // ═════════════════════════ Exportar / importar la bóveda ═════════════════════════

    private async void ExportVault()
    {
        if (_isPrivate)
        {
            Info("La bóveda no está disponible en ventanas privadas.");
            return;
        }

        try
        {
            if (!await UnlockVault()) return;
            var all = Shared.Vault.ListAll();
            if (all.Count == 0)
            {
                Info("La bóveda está vacía: no hay nada que exportar.");
                return;
            }

            // Reconfirma tu identidad con la contraseña de Windows antes de sacar nada.
            char[] probe = await Shared.Vault.RevealPasswordAsync(all[0].Id);
            Array.Clear(probe);

            string? pass = Extras.PromptPassword(this, "Exportar bóveda",
                $"Se exportarán {all.Count} credenciales a un archivo cifrado.\n\n" +
                "Elige una contraseña para proteger el archivo. Sin ella no se podrá abrir, y no se puede recuperar.",
                confirm: true);
            if (pass == null) return;

            using var dlg = new SaveFileDialog
            {
                Title = "Exportar bóveda cifrada", Filter = "Bóveda Zhaitos (*.zhvault)|*.zhvault", DefaultExt = "zhvault",
                FileName = $"ZhaitosBoveda-{DateTime.Now:yyyyMMdd}.zhvault", OverwritePrompt = true
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            var entries = new List<VaultEntry>();
            int skipped = 0;
            foreach (var c in all)
            {
                try
                {
                    char[] p = await Shared.Vault.GetPasswordForAutofillAsync(c.Id, c.Origin);
                    try { entries.Add(new VaultEntry { u = c.Origin, n = c.Username, p = new string(p) }); }
                    finally { Array.Clear(p); }
                }
                catch
                {
                    skipped++;
                }
            }

            byte[] file = await Task.Run(() => Extras.SealExport(entries, pass));
            File.WriteAllBytes(dlg.FileName, file);
            Info($"Bóveda exportada: {entries.Count} credenciales{(skipped > 0 ? $" ({skipped} omitidas)" : "")}.\n\n" +
                 "Guarda el archivo y su contraseña en lugares distintos.");
        }
        catch (VaultAuthenticationException)
        {
            Info("Verificación cancelada. No se exportó nada.");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("No se pudo exportar la bóveda:\n\n" + ex.Message);
        }
    }

    private async void ImportVault()
    {
        if (_isPrivate)
        {
            Info("La bóveda no está disponible en ventanas privadas.");
            return;
        }

        try
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Importar bóveda cifrada", Filter = "Bóveda Zhaitos (*.zhvault)|*.zhvault|Todos los archivos|*.*"
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            if (new FileInfo(dlg.FileName).Length > 20 * 1024 * 1024)
            {
                Info("El archivo es demasiado grande para ser una bóveda exportada.");
                return;
            }

            string? pass = Extras.PromptPassword(this, "Importar bóveda",
                "Escribe la contraseña que elegiste al exportar este archivo.", confirm: false);
            if (pass == null) return;

            string path = dlg.FileName;
            List<VaultEntry> entries;
            try
            {
                entries = await Task.Run(() => Extras.OpenExport(File.ReadAllBytes(path), pass));
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                Info("Contraseña incorrecta o archivo dañado. No se importó nada.");
                return;
            }

            if (entries.Count == 0)
            {
                Info("El archivo no contiene credenciales.");
                return;
            }
            if (!await UnlockVault()) return;

            var items = entries.Select(x => (Url: x.u, User: x.n, Password: x.p.ToCharArray())).ToList();
            var r = await Task.Run(() => Shared.Vault.ImportCredentials(items));
            foreach (var it in items) Array.Clear(it.Password);
            UpdateKeys();
            Info($"Importación terminada.\n\nNuevas: {r.Added}\nActualizadas: {r.Updated}\nOmitidas: {r.Skipped}");
        }
        catch (VaultAuthenticationException)
        {
            Info("Verificación cancelada. No se importó nada.");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("No se pudo importar la bóveda:\n\n" + ex.Message);
        }
    }


    private void OnResource(BrowserTab tab, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (tab.IsLibrary) return;
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u)) return;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return;

        var core = tab.View.CoreWebView2;
        string pageUrl = core?.Source ?? "";
        string pageHost = Uri.TryCreate(pageUrl, UriKind.Absolute, out var pu) ? pu.Host.ToLowerInvariant() : "";
        bool isDoc = e.ResourceContext == CoreWebView2WebResourceContext.Document;
        bool mainDoc = isDoc && tab.NavUri != null && tab.NavUri == u;
        // Una redirección de la página principal (p. ej. a www.) no debe tratarse como un iframe de anuncios.
        bool likelyMain = mainDoc || (isDoc && tab.Loading && tab.NavUri != null &&
            AdEngine.RegDomain(u.Host.ToLowerInvariant()) == AdEngine.RegDomain(tab.NavUri.Host.ToLowerInvariant()));
        if (tab.SafeNav && isDoc && likelyMain)
        {
            // Reintento tras un atasco: el documento principal pasa sin ningún trabajo extra.
            try { e.Request.Headers.SetHeader("Sec-GPC", "1"); } catch { }
            return;
        }

        string siteHost = mainDoc ? u.Host.ToLowerInvariant() : pageHost;
        bool off = IsShieldOff(siteHost);
        bool essentialTwitch = Compat.IsOfficialTwitchRequest(pageHost, u);

        // V120: no filtrar recursos oficiales de Twitch necesarios para sesion, integridad y GraphQL.
        // Los servicios publicitarios y dominios de terceros siguen pasando por el Escudo.
        if (!off && !essentialTwitch)
        {
            // Anuncios de YouTube: se piden a su propio dominio, por eso se filtran por ruta.
            if (Shared.Settings.YouTubeAds && YouTube.IsAdRequest(u))
            {
                e.Response = core!.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
                Shared.Blocked++;
                return;
            }

            // Capa rápida: dominios de anuncios y rastreo conocidos.
            if (Shield.IsTracker(u.Host) && !(pageHost.Length > 0 && Shield.SameSite(pageHost, u.Host)))
            {
                RespondBlocked(core!, e, u, null);
                Shared.Blocked++;
                if (Shared.Blocked % 5 == 1) BeginInvoke(new Action(UpdatePerf));
                return;
            }

            // Motor con las listas de Brave (la navegación principal nunca se bloquea por aquí).
            var engine = Shared.Settings.ListEngine ? AdLists.Engine : null;
            if (engine != null && !likelyMain)
            {
                var flags = FlagsFor(tab, pageUrl, pageHost);
                if ((flags & PageFlags.AllowAll) == 0)
                {
                    var rule = engine.ShouldBlock(u.AbsoluteUri, pageHost, MapType(e.ResourceContext));
                    if (rule != null)
                    {
                        RespondBlocked(core!, e, u, rule.Redirect);
                        Shared.Blocked++;
                        if (Shared.Blocked % 5 == 1) BeginInvoke(new Action(UpdatePerf));
                        return;
                    }
                }
            }
        }

        try { e.Request.Headers.SetHeader("Sec-GPC", "1"); } catch { }
        if (Shared.Settings.TrimReferer && !essentialTwitch) Extras.TrimReferer(e.Request.Headers, u);

        // Scriptlets: se registran FUERA de la petición. Nunca se retiene la página principal esperando al motor.
        // (Al escribir una dirección ya se registraron antes de navegar; aquí cubre enlaces y redirecciones.)
        if (mainDoc && core != null && !tab.SafeNav)
        {
            var engine = Shared.Settings.ListEngine ? AdLists.Engine : null;
            bool want = !off && !Compat.IsBuiltin(siteHost) && engine != null && engine.HasScriptlets(siteHost);
            if (want || tab.ScriptletId != null)
            {
                string h = siteHost;
                try { BeginInvoke(new Action(() => _ = RegisterScriptletsAsync(tab, h, want ? engine : null))); }
                catch { }
            }
        }
    }

    private void RespondBlocked(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e, Uri u, string? redirect)
    {
        var env = core.Environment;
        if (redirect != null && AdResources.TryGet(redirect, out var data, out var type))
        {
            e.Response = env.CreateWebResourceResponse(new MemoryStream(data), 200, "OK",
                "Content-Type: " + type + "\nCache-Control: no-store");
        }
        else if (e.ResourceContext == CoreWebView2WebResourceContext.Document)
        {
            string html = "<html><body style='background:#000;color:#bbb;font:14px Consolas,monospace;padding:40px'>" +
                          "<b style='color:#d9c6d3'>ESCUDO</b><br><br>" + System.Net.WebUtility.HtmlEncode(u.Host) +
                          " está bloqueado por publicidad, rastreo o telemetría.</body></html>";
            var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html));
            e.Response = env.CreateWebResourceResponse(stream, 403, "Blocked", "Content-Type: text/html; charset=utf-8");
        }
        else
        {
            e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
        }
    }

    private static ReqType MapType(CoreWebView2WebResourceContext ctx)
    {
        switch (ctx.ToString())
        {
            case "Document": return ReqType.Subdocument;
            case "Stylesheet": return ReqType.Stylesheet;
            case "Image": return ReqType.Image;
            case "Media": return ReqType.Media;
            case "Font": return ReqType.Font;
            case "Script": return ReqType.Script;
            case "XmlHttpRequest": case "Fetch": return ReqType.Xhr;
            case "Websocket": case "WebSocket": return ReqType.WebSocket;
            case "Ping": case "CspViolationReport": return ReqType.Ping;
            default: return ReqType.Other;
        }
    }

    private PageFlags FlagsFor(BrowserTab tab, string pageUrl, string pageHost)
    {
        if (tab.FlagsUrl == pageUrl) return tab.Flags;
        var engine = AdLists.Engine;
        tab.Flags = engine == null || pageUrl.Length == 0 ? PageFlags.None : engine.GetPageFlags(pageUrl, pageHost);
        tab.FlagsUrl = pageUrl;
        return tab.Flags;
    }

    internal static bool IsShieldOff(string host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        foreach (string h in Shared.Settings.ShieldOff)
            if (host == h || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // ───────────── Ocultar elementos (filtros cosméticos) ─────────────

    private async Task ApplyCosmetics(BrowserTab tab)
    {
        try
        {
            var c = tab.View.CoreWebView2;
            var engine = Shared.Settings.ListEngine ? AdLists.Engine : null;
            if (c == null || engine == null || tab.IsLibrary) return;
            string source = c.Source;
            if (!Uri.TryCreate(source, UriKind.Absolute, out var u) ||
                (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) return;
            string host = u.Host.ToLowerInvariant();
            if (IsShieldOff(host)) return;

            var flags = FlagsFor(tab, source, host);
            if ((flags & (PageFlags.AllowAll | PageFlags.NoCosmetic)) != 0) return;

            var done = new HashSet<string>(StringComparer.Ordinal);
            var first = engine.HostSelectors(host, flags);
            foreach (string sel in first) done.Add(sel);
            if (first.Count > 0) await c.ExecuteScriptAsync(AdEngine.InjectCssJs(AdEngine.HideCss(first)));

            var procedural = engine.HostProcedural(host, flags);
            if (procedural.Count > 0) await c.ExecuteScriptAsync(AdEngine.ProceduralJs(procedural));

            for (int pass = 0; pass < 3; pass++)
            {
                if (pass > 0) await Task.Delay(pass == 1 ? 1200 : 3500);
                if (tab.View.IsDisposed || tab.View.CoreWebView2 != c || c.Source != source) return;

                string raw = await c.ExecuteScriptAsync(AdEngine.CollectJs);
                if (string.IsNullOrEmpty(raw) || raw == "null") continue;
                using var doc = JsonDocument.Parse(raw);
                static List<string> Strings(JsonElement root, string name)
                {
                    if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) return new List<string>();
                    return value.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString())
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(x => x!)
                        .Take(20_000)
                        .ToList();
                }
                var classes = Strings(doc.RootElement, "c");
                var ids = Strings(doc.RootElement, "i");
                var more = engine.ClassIdSelectors(host, classes, ids, flags, done);
                if (more.Count > 0) await c.ExecuteScriptAsync(AdEngine.InjectCssJs(AdEngine.HideCss(more)));
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    private void OnPermission(BrowserTab tab, CoreWebView2PermissionRequestedEventArgs e)
    {
        string site = Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) ? u.Host : e.Uri;
        string? what = null, kind = null;
        switch (e.PermissionKind)
        {
            case CoreWebView2PermissionKind.Camera: what = "usar la cámara"; kind = "cámara"; break;
            case CoreWebView2PermissionKind.Microphone: what = "usar el micrófono"; kind = "micrófono"; break;
            case CoreWebView2PermissionKind.Geolocation: what = "conocer tu ubicación"; kind = "ubicación"; break;
            case CoreWebView2PermissionKind.ClipboardRead: what = "leer el portapapeles"; kind = "portapapeles"; break;
        }

        if (what == null || kind == null)
        {
            e.State = CoreWebView2PermissionState.Deny;
            return;
        }

        if (Extras.IsPermBlocked(site, kind))
        {
            e.SavesInProfile = false;
            e.State = CoreWebView2PermissionState.Deny;
            if (!_isPrivate) Extras.LogPerm(site, kind, "bloqueado (lista)");
            return;
        }

        var deferral = e.GetDeferral();
        BeginInvoke(new Action(() =>
        {
            try
            {
                int r = Ask("Permiso solicitado",
                    $"{site} quiere {what}.\n\nEl permiso se concede solo para esta visita.",
                    "Permitir esta vez", "Bloquear", "Bloquear siempre");
                e.SavesInProfile = false;
                bool allow = r == 0;
                e.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                if (r == 2) Extras.BlockPerm(site, kind);
                if (!_isPrivate)
                    Extras.LogPerm(site, kind, allow ? "permitido (esta vez)" : r == 2 ? "bloqueado siempre" : "bloqueado");
                if (allow && (e.PermissionKind == CoreWebView2PermissionKind.Camera ||
                              e.PermissionKind == CoreWebView2PermissionKind.Microphone))
                    tab.MediaGranted = true;
            }
            finally
            {
                deferral.Complete();
            }
        }));
    }

    private static void CloseNativeDownloadFlyout(CoreWebView2? core)
    {
        if (core == null) return;
        try
        {
            // Disponible en Runtime/SDK WebView2 recientes. Reflexión mantiene compatibilidad de compilación.
            var close = core.GetType().GetMethod("CloseDefaultDownloadDialog", Type.EmptyTypes);
            close?.Invoke(core, null);
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    private void OnNavigationStarting(BrowserTab tab, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Shield.AllowedScheme(e.Uri))
        {
            e.Cancel = true;
            return;
        }

        // Una navegación nueva (no una redirección ni el reintento) empieza de cero.
        if (!e.IsRedirected && tab.NavTarget != e.Uri)
        {
            tab.WatchRetried = false;
            tab.SafeNav = false;
        }
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var navUri)) tab.NavUri = navUri;
        if (!tab.SafeNav) RefreshTrackingLevels();

        if (navUri != null && (navUri.Scheme == Uri.UriSchemeHttp || navUri.Scheme == Uri.UriSchemeHttps) &&
            !StartPage.IsStartPage(e.Uri) && !LibHost.IsLibraryUrl(e.Uri))
            ApplyZoom(tab, navUri.Host);
        else
            ApplyZoom(tab, null);

        if (LibHost.IsLibraryUrl(e.Uri))
        {
            tab.IsLibrary = true;
            try { LibHost.Attach(this, tab); }
            catch (Exception ex)
            {
                Program.Log(ex);
                e.Cancel = true;
                Info("No se pudo abrir la Biblioteca:\n\n" + ex.Message);
                return;
            }
        }
        else if (tab.IsLibrary)
        {
            // La pestaña sale de la Biblioteca (por ejemplo, al abrir uno de tus sitios): vuelve a tener
            // escudo, bloqueo de anuncios y de YouTube. El puente de la Biblioteca solo responde a library.zhaid.
            tab.IsLibrary = false;
            _ = AddYouTube(tab);
        }

        if (Shield.TryStripTracking(e.Uri, out var clean))
        {
            e.Cancel = true;
            tab.View.CoreWebView2?.Navigate(clean);
            return;
        }

        if (Shared.Settings.HttpsOnly && e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(e.Uri, UriKind.Absolute, out var hu) &&
            !Shield.IsLocal(hu.Host) && !Shared.HttpAllowed.Contains(hu.Host))
        {
            e.Cancel = true;
            var secure = new UriBuilder(hu) { Scheme = Uri.UriSchemeHttps, Port = hu.IsDefaultPort ? -1 : hu.Port };
            tab.UpgradedFrom = e.Uri;
            tab.View.CoreWebView2?.Navigate(secure.Uri.AbsoluteUri);
            return;
        }

        tab.Loading = true;
        if (tab == _current) UpdateView();
        if (navUri != null && (navUri.Scheme == Uri.UriSchemeHttp || navUri.Scheme == Uri.UriSchemeHttps) &&
            !StartPage.IsStartPage(e.Uri) && !LibHost.IsLibraryUrl(e.Uri))
            ArmWatchdog(tab, e.Uri);
    }

    private void OnNavigationCompleted(BrowserTab tab, CoreWebView2NavigationCompletedEventArgs e)
    {
        var c = tab.View.CoreWebView2;
        if (c == null) return;

        tab.Loading = false;
        if (e.IsSuccess || e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            DisarmWatchdog(tab);
            tab.WatchRetried = false;
            tab.SafeNav = false;
        }

        string? upgradedFrom = tab.UpgradedFrom;
        tab.UpgradedFrom = null;
        if (upgradedFrom != null && !e.IsSuccess &&
            e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled &&
            !Extras.IsCertError(e.WebErrorStatus) &&
            Uri.TryCreate(upgradedFrom, UriKind.Absolute, out var plain))
        {
            BeginInvoke(new Action(() =>
            {
                int r = Ask("Conexión no segura",
                    $"{plain.Host} no admite conexión cifrada (HTTPS).\n\n" +
                    "Si continúas, lo que escribas en este sitio viajará sin cifrar. No introduzcas contraseñas ni datos personales.",
                    "Volver", "Abrir sin cifrar");
                if (r == 1)
                {
                    Shared.HttpAllowed.Add(plain.Host);
                    tab.View.CoreWebView2?.Navigate(upgradedFrom);
                }
            }));
        }

        bool isStart = StartPage.IsStartPage(c.Source);
        bool isLocal = isStart || LibHost.IsLibraryUrl(c.Source);
        tab.Title = isStart ? "Nueva pestaña" : string.IsNullOrWhiteSpace(c.DocumentTitle) ? c.Source : c.DocumentTitle;
        UpdateHeader(tab);

        if (isStart)
        {
            _ = c.ExecuteScriptAsync(StartPage.DataScript(_isPrivate));
            if (tab == _current && !_addr.Focused) tab.View.Focus();
        }

        if (tab == _current)
        {
            if (!_addr.Focused) _omnibox?.SetBrowserText(DisplayUrl(c.Source));
            UpdateView();
            UpdateLock();
            UpdateKeys();
            UpdateWindowTitle();
        }

        if (!_isPrivate && !isLocal && Shared.Settings.SaveHistory && e.IsSuccess &&
            c.Source.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            Shared.History.Insert(0, new Item { Title = tab.Title, Url = c.Source });
            if (Shared.History.Count > 1000) Shared.History.RemoveRange(1000, Shared.History.Count - 1000);
            Store.Save("history.json", Shared.History);
        }
    }

    private void OnDownload(CoreWebView2DownloadStartingEventArgs e)
    {
        string uri = e.DownloadOperation.Uri ?? "";
        string name = Path.GetFileName(e.ResultFilePath);
        string host = "";
        try { host = new Uri(uri).Host; } catch { }
        bool allowedSite = Shared.Settings.DownloadAllowedSites.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
        bool risky = Shield.IsRiskyFile(e.ResultFilePath);
        string mode = Shared.Settings.DownloadShield ?? "strict";
        bool priv = _isPrivate;
        void Record(string action) { if (!priv) ShieldLog.Add(action, host, name, uri); }

        DownloadCenter.Notify = Flash;
        DownloadItem? dl = priv ? null : DownloadCenter.Track(e.DownloadOperation, e.ResultFilePath);
        if (priv) DownloadScanner.WatchPrivate(e.DownloadOperation, e.ResultFilePath, Flash);

        // Estricto: ninguna web puede iniciar una descarga silenciosa. Los archivos ejecutables tampoco pasan automáticamente.
        // La descarga solo continúa después de una decisión explícita del usuario, salvo que el sitio haya sido permitido manualmente.
        if (mode.Equals("strict", StringComparison.OrdinalIgnoreCase) && !allowedSite)
        {
            var deferral = e.GetDeferral();
            BeginInvoke(new Action(() =>
            {
                try
                {
                    int r = Ask("Escudo · intento de descarga bloqueado",
                        $"Sitio: {(host.Length > 0 ? host : "desconocido")}\nArchivo: {name}\nOrigen: {uri}\n\n" +
                        "Una página intentó iniciar una descarga. Zhaitos la mantiene bloqueada hasta que tú la autorices." +
                        (risky ? "\n\nADVERTENCIA: el tipo de archivo puede ejecutar código en Windows." : ""),
                        "Mantener bloqueada", "Permitir una vez");
                    if (r != 1) { e.Cancel = true; dl?.MarkCancelled(); Shared.Blocked++; Record("Bloqueada por el Escudo"); Flash("Escudo: descarga bloqueada · " + name); }
                    else { Record(risky ? "Permitida una vez (ejecutable)" : "Permitida una vez"); Flash("Descarga autorizada una vez · " + name); }
                }
                finally { deferral.Complete(); }
            }));
            return;
        }

        if (mode.Equals("strict", StringComparison.OrdinalIgnoreCase) && allowedSite) Record("Permitida (sitio autorizado)");
        if (!risky) { Flash("Descargando " + name + "  ·  Ctrl+J"); return; }
        var riskyDeferral = e.GetDeferral();
        BeginInvoke(new Action(() =>
        {
            try
            {
                int r = Ask("Descarga potencialmente peligrosa", $"Archivo: {name}\nOrigen: {uri}\n\nEste tipo de archivo puede ejecutar programas en tu PC.", "Cancelar", "Descargar");
                if (r != 1) { e.Cancel = true; dl?.MarkCancelled(); Shared.Blocked++; Record("Ejecutable cancelado"); }
                else { Record("Ejecutable permitido"); Flash("Descargando " + name + "  ·  Ctrl+J"); }
            }
            finally { riskyDeferral.Complete(); }
        }));
    }

    // ═════════════════════════ Bóveda de contraseñas ═════════════════════════

    private void OnWebMessage(CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (YouTube.TryCount(e.WebMessageAsJson, e.Source)) return;

        if (StartPage.IsStartPage(e.Source))
        {
            // La página de inicio solo puede cambiar el buscador, y solo a uno de la lista cerrada.
            try
            {
                var em = JsonSerializer.Deserialize<EngineMsg>(e.WebMessageAsJson);
                if (em?.kind == "zb-engine" && StartPage.TrySetEngine(em.engine))
                {
                    foreach (var w in Shared.Windows.ToList())
                    {
                        w.RefreshStartPages();
                        w.UpdateEnginePicker();
                    }
                }
                else if (em?.kind == "zb-suggest")
                {
                    string q = em.query?.Trim() ?? "";
                    if (q.Length > 0 && _current?.View.CoreWebView2 != null)
                    {
                        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        var items = BuildOmniboxSuggestions()
                            .Where(x => words.All(w => (x.Title + " " + x.Url).Contains(w, StringComparison.OrdinalIgnoreCase)))
                            .OrderByDescending(x => (x.Url.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 110 : x.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 90 : 0) + x.Score)
                            .GroupBy(x => x.Url, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(7)
                            .Select(x => new { title = x.Title, url = x.Url }).ToArray();
                        _current.View.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "zb-suggestions", items }));
                    }
                }
                else if (em?.kind == "zb-action")
                {
                    Action? act = em.engine switch
                    {
                        "favorites" => ShowFavorites,
                        "history" => () => ShowItems(Shared.History, "Historial", "history.json"),
                        "vault" => ShowVault,
                        "library" => OpenLibrary,
                        _ => null
                    };
                    if (act != null) BeginInvoke(act);
                }
            }
            catch
            {
            }
            return;
        }

        if (_isPrivate) return;
        if (LibHost.TryHandleDetect(this, e.WebMessageAsJson, e.Source)) return;

        CredMsg? m;
        try { m = JsonSerializer.Deserialize<CredMsg>(e.WebMessageAsJson); }
        catch { return; }

        if (m == null || m.kind != "zb-cred" || string.IsNullOrEmpty(m.pass) ||
            m.pass.Length > PasswordVault.MaxPasswordLength) return;
        if (DateTime.UtcNow - _lastCredPrompt < TimeSpan.FromSeconds(5)) return;
        _lastCredPrompt = DateTime.UtcNow;

        char[] pwd = m.pass.ToCharArray();
        m.pass = "";
        string page = e.Source;
        string user = string.IsNullOrWhiteSpace(m.user) ? "(sin usuario)" : m.user.Trim();
        string action = m.action ?? "";

        BeginInvoke(new Action(() => _ = OfferSave(page, action, user, pwd)));
    }

    private async Task OfferSave(string page, string action, string user, char[] pwd)
    {
        try
        {
            var decision = CredentialSavePolicy.Evaluate(
                new CredentialSaveContext(page, action, _isPrivate, IsTopLevelFrame: true,
                    CertificateValid: true, NavigationFlaggedUnsafe: false));
            if (!decision.Allowed) return;

            bool unlocked = Shared.Vault.IsUnlocked;
            CredentialSummary? existing = null;
            if (unlocked)
            {
                if (Shared.Vault.IsNeverSave(page)) return;
                existing = Shared.Vault.FindForOrigin(page).FirstOrDefault(x => x.Username == user);
                if (existing != null)
                {
                    char[] old = await Shared.Vault.GetPasswordForAutofillAsync(existing.Id, page);
                    try
                    {
                        if (new ReadOnlySpan<char>(old).SequenceEqual(new ReadOnlySpan<char>(pwd))) return;
                    }
                    finally
                    {
                        Array.Clear(old);
                    }
                }
            }

            string origin = OriginNormalizer.Normalize(page);
            string warning = decision.RequiresExtraConfirmation ? "\n\nATENCIÓN: " + decision.Reason : "";
            string unlockNote = unlocked ? "" : "\n\nSe pedirá la contraseña de tu cuenta de Windows para abrir la bóveda.";
            int r = Ask("Bóveda de contraseñas",
                $"¿{(existing != null ? "Actualizar" : "Guardar")} la contraseña de «{user}» para {origin}?\n\n" +
                "Se cifrará con AES-256-GCM, protegida por tu cuenta de Windows, y solo se rellenará en este sitio exacto." +
                warning + unlockNote,
                existing != null ? "Actualizar" : "Guardar", "Ahora no", "Nunca aquí");
            if (r != 0 && r != 2) return;

            await Shared.Vault.UnlockAsync();
            if (r == 0)
            {
                if (Shared.Vault.IsNeverSave(page)) return;
                Shared.Vault.SaveCredential(page, user, pwd);
                Flash("Contraseña guardada en la bóveda");
            }
            else
            {
                Shared.Vault.SetNeverSave(page, true);
            }

            UpdateKeys();
        }
        catch (VaultAuthenticationException ex)
        {
            Flash("Bóveda: " + ex.Message.Split('\n')[0]);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("No se pudo guardar la contraseña:\n\n" + ex.Message);
        }
        finally
        {
            Array.Clear(pwd);
        }
    }

    private async void ShowVault()
    {
        if (_isPrivate)
        {
            Info("La bóveda no está disponible en ventanas privadas.");
            return;
        }

        if (!await UnlockVault()) return;

        if (Shared.Vault.RecoveredFromBackup)
            Info("La bóveda estaba dañada y se restauró automáticamente desde la copia de seguridad.");

        using var f = Ui.DarkForm("Bóveda de contraseñas", Ui.S(900), Ui.S(560));
        var list = Ui.DarkList();
        var items = new List<CredentialSummary>();

        void Fill()
        {
            items = Shared.Vault.ListAll().ToList();
            list.Items.Clear();
            foreach (var c in items)
                list.Items.Add($"{c.Origin,-38} {c.Username,-30} {c.UpdatedUtc.ToLocalTime():dd/MM/yyyy}");
        }

        CredentialSummary? Selected() =>
            list.SelectedIndex >= 0 && list.SelectedIndex < items.Count ? items[list.SelectedIndex] : null;

        Fill();

        var note = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(48), ForeColor = Ui.Dim, Font = Ui.Mono(9),
            Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(12), 0),
            Text = "AES-256-GCM + HMAC-SHA256. Clave maestra protegida por tu cuenta de Windows (DPAPI) y acceso con tu " +
                   "contraseña de Windows. Se bloquea sola a los 5 minutos, al bloquear Windows o al suspender."
        };

        var row = Ui.ButtonRow();
        row.Controls.Add(Ui.DialogButton("Rellenar aquí", () =>
        {
            var c = Selected();
            if (c == null) return;
            f.Close();
            _ = FillCredential(c);
        }, primary: true));
        row.Controls.Add(Ui.DialogButton("Copiar (30 s)", () =>
        {
            var c = Selected();
            if (c != null) _ = CopyPassword(c.Id);
        }));
        row.Controls.Add(Ui.DialogButton("Eliminar", () =>
        {
            var c = Selected();
            if (c == null) return;
            if (Ask("Eliminar credencial", $"¿Eliminar la contraseña de «{c.Username}» en {c.Origin}?",
                    "Eliminar", "Cancelar") == 0)
            {
                Shared.Vault.DeleteCredential(c.Id);
                Fill();
            }
        }));
        row.Controls.Add(Ui.DialogButton("Importar", () =>
        {
            f.Close();
            BeginInvoke(new Action(ShowImport));
        }));
        row.Controls.Add(Ui.DialogButton("Datos personales", () =>
        {
            f.Close();
            BeginInvoke(new Action(ShowIdentities));
        }));
        row.Controls.Add(Ui.DialogButton("Bloquear", () =>
        {
            Shared.Vault.Lock();
            f.Close();
        }));

        f.Controls.Add(list);
        f.Controls.Add(note);
        f.Controls.Add(Ui.DialogHeader($"Llaves guardadas · {items.Count}"));
        f.Controls.Add(row);

        string? src = _current?.View.CoreWebView2?.Source;
        if (src != null && OriginNormalizer.TryNormalize(src, out var origin, out _))
        {
            int idx = items.FindIndex(x => x.Origin == origin);
            if (idx >= 0) list.SelectedIndex = idx;
        }

        list.DoubleClick += (s, e) =>
        {
            var c = Selected();
            if (c == null) return;
            f.Close();
            _ = FillCredential(c);
        };

        f.ShowDialog(this);
        UpdateKeys();
    }

    private async Task FillCredential(CredentialSummary cred)
    {
        var c = _current?.View.CoreWebView2;
        if (c == null) return;

        char[] pwd;
        try
        {
            pwd = await Shared.Vault.GetPasswordForAutofillAsync(cred.Id, c.Source);
        }
        catch (VaultOriginException)
        {
            Info($"Esta contraseña pertenece a {cred.Origin} y no coincide con la página actual.\n\nPor seguridad no se rellenará.");
            return;
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("No se pudo leer la credencial:\n\n" + ex.Message);
            return;
        }

        try
        {
            string user = cred.Username == "(sin usuario)" ? "" : cred.Username;
            string js = "(()=>{const u=" + JsonSerializer.Serialize(user) +
                        ";const p=" + JsonSerializer.Serialize(new string(pwd)) + ";" + FillScriptBody + "})()";
            string result = await c.ExecuteScriptAsync(js);
            if (result != "true") Info("No se encontró un campo de contraseña en esta página.");
        }
        finally
        {
            Array.Clear(pwd);
        }
    }

    private async Task CopyPassword(Guid id)
    {
        char[] pwd;
        try
        {
            pwd = await Shared.Vault.RevealPasswordAsync(id);
        }
        catch (Exception ex)
        {
            Info(ex.Message);
            return;
        }

        string secret = new string(pwd);
        Array.Clear(pwd);

        try
        {
            Clipboard.SetText(secret);
        }
        catch
        {
            Info("No se pudo usar el portapapeles.");
            return;
        }

        var clearTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        clearTimer.Tick += (s, e) =>
        {
            clearTimer.Stop();
            clearTimer.Dispose();
            try
            {
                if (Clipboard.ContainsText() && Clipboard.GetText() == secret) Clipboard.Clear();
            }
            catch
            {
            }
        };
        clearTimer.Start();

        Info("Contraseña copiada.\n\nEl portapapeles se vaciará automáticamente en 30 segundos.");
    }

    private void OnVaultLocked(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(UpdateKeys)); } catch { }
    }

    private async Task<bool> UnlockVault()
    {
        try
        {
            await Shared.Vault.UnlockAsync();
            UpdateKeys();
            return true;
        }
        catch (VaultAuthenticationException ex)
        {
            if (!ex.Message.Contains("cancelada")) Info(ex.Message);
            return false;
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("No se pudo abrir la bóveda:\n\n" + ex.Message);
            return false;
        }
    }

    // ───────────── Datos personales (cifrados en la bóveda) ─────────────

    private async void ShowIdentities()
    {
        if (_isPrivate)
        {
            Info("La bóveda no está disponible en ventanas privadas.");
            return;
        }
        if (!await UnlockVault()) return;

        using var f = Ui.DarkForm("Datos personales", Ui.S(860), Ui.S(520));
        var list = Ui.DarkList();
        var items = new List<IdentityData>();

        void Fill()
        {
            items = Shared.Vault.ListIdentities().ToList();
            list.Items.Clear();
            foreach (var i in items)
                list.Items.Add($"{(string.IsNullOrWhiteSpace(i.Label) ? "(sin nombre)" : i.Label),-22} {i.Name,-24} {i.Email,-30} {i.Phone}");
        }

        IdentityData? Selected() =>
            list.SelectedIndex >= 0 && list.SelectedIndex < items.Count ? items[list.SelectedIndex] : null;

        Fill();
        if (items.Count > 0) list.SelectedIndex = 0;

        var note = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(40), ForeColor = Ui.Dim, Font = Ui.Mono(9),
            Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(12), 0),
            Text = "Nombre, correo, teléfono y dirección cifrados en la bóveda. Solo se rellenan cuando tú lo pides."
        };

        var row = Ui.ButtonRow();
        row.Controls.Add(Ui.DialogButton("Rellenar aquí", () =>
        {
            var d = Selected();
            if (d == null) return;
            f.Close();
            _ = FillIdentity(d);
        }, primary: true));
        row.Controls.Add(Ui.DialogButton("Añadir", () =>
        {
            var d = new IdentityData { Label = "Personal" };
            if (EditIdentity(d)) { Shared.Vault.SaveIdentity(d); Fill(); }
        }));
        row.Controls.Add(Ui.DialogButton("Editar", () =>
        {
            var d = Selected();
            if (d != null && EditIdentity(d)) { Shared.Vault.SaveIdentity(d); Fill(); }
        }));
        row.Controls.Add(Ui.DialogButton("Eliminar", () =>
        {
            var d = Selected();
            if (d == null) return;
            if (Ask("Eliminar perfil", $"¿Eliminar «{d.Label}»?", "Eliminar", "Cancelar") == 0)
            {
                Shared.Vault.DeleteIdentity(d.Id);
                Fill();
            }
        }));

        list.DoubleClick += (s, e) =>
        {
            var d = Selected();
            if (d == null) return;
            f.Close();
            _ = FillIdentity(d);
        };

        f.Controls.Add(list);
        f.Controls.Add(note);
        f.Controls.Add(Ui.DialogHeader($"Datos personales · {items.Count}"));
        f.Controls.Add(row);
        f.ShowDialog(this);
    }

    private bool EditIdentity(IdentityData d)
    {
        using var f = Ui.DarkForm("Perfil personal", Ui.S(560), Ui.S(470));
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false;

        var fields = new (string Label, Func<string> Get, Action<string> Set)[]
        {
            ("Nombre del perfil", () => d.Label, v => d.Label = v),
            ("Nombre completo", () => d.Name, v => d.Name = v),
            ("Correo", () => d.Email, v => d.Email = v),
            ("Teléfono", () => d.Phone, v => d.Phone = v),
            ("Dirección", () => d.Address, v => d.Address = v),
            ("Ciudad", () => d.City, v => d.City = v),
            ("Código postal", () => d.PostalCode, v => d.PostalCode = v),
            ("País", () => d.Country, v => d.Country = v)
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = fields.Length, BackColor = Ui.Bg,
            Padding = new Padding(Ui.S(14), Ui.S(10), Ui.S(14), Ui.S(4))
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(150)));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var boxes = new List<TextBox>();
        for (int i = 0; i < fields.Length; i++)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(36)));
            grid.Controls.Add(new Label
            {
                Text = fields[i].Label.ToUpperInvariant(), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Ui.Dim, Font = Ui.Type(8, FontStyle.Bold)
            }, 0, i);

            var tb = new TextBox { Text = fields[i].Get(), Font = Ui.Mono(10), MaxLength = PasswordVault.MaxFieldLength };
            boxes.Add(tb);
            var holder = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, Ui.S(3), 0, Ui.S(3)), BackColor = Ui.Bg };
            holder.Controls.Add(Ui.InputBox(tb));
            grid.Controls.Add(holder, 1, i);
        }

        bool saved = false;
        var row = Ui.ButtonRow(rightToLeft: true);
        row.Controls.Add(Ui.DialogButton("Guardar", () =>
        {
            for (int i = 0; i < fields.Length; i++) fields[i].Set(boxes[i].Text.Trim());
            saved = true;
            f.Close();
        }, primary: true));
        row.Controls.Add(Ui.DialogButton("Cancelar", f.Close));

        f.Controls.Add(grid);
        f.Controls.Add(Ui.DialogHeader("Perfil personal · cifrado"));
        f.Controls.Add(row);
        f.ShowDialog(this);
        return saved;
    }

    private async Task FillIdentity(IdentityData d)
    {
        var c = _current?.View.CoreWebView2;
        if (c == null || StartPage.IsStartPage(c.Source) || LibHost.IsLibraryUrl(c.Source)) return;
        if (!c.Source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            Info("Por seguridad, los datos personales solo se rellenan en sitios HTTPS.");
            return;
        }

        string json = JsonSerializer.Serialize(new
        {
            name = d.Name, email = d.Email, phone = d.Phone, address = d.Address,
            city = d.City, postal = d.PostalCode, country = d.Country
        });
        string result = await c.ExecuteScriptAsync("(()=>{const d=" + json + ";" + IdentityFillBody + "})()");
        Flash(int.TryParse(result, out int n) && n > 0 ? $"{n} campos rellenados" : "No se encontraron campos que rellenar");
    }

    // ───────────── Importar desde otros navegadores ─────────────

    private void ShowImport()
    {
        if (_isPrivate)
        {
            Info("La importación no está disponible en ventanas privadas.");
            return;
        }

        var sources = BrowserImporter.Detect();
        using var f = Ui.DarkForm("Importar datos", Ui.S(780), Ui.S(560));
        var list = Ui.DarkList();
        if (sources.Count == 0) list.Items.Add("No se encontraron otros navegadores en este PC. Usa los botones de archivo.");
        foreach (var s in sources) list.Items.Add(s.ToString());
        if (sources.Count > 0) list.SelectedIndex = 0;

        CheckBox Check(string text) => new()
        {
            Text = text, Checked = true, AutoSize = true, ForeColor = Ui.Fg, BackColor = Ui.Bg, FlatStyle = FlatStyle.Flat,
            Font = Ui.Mono(9.5f), Margin = new Padding(0, 0, Ui.S(22), 0), Cursor = Cursors.Hand
        };
        var cbBookmarks = Check("Favoritos");
        var cbHistory = Check("Historial");
        var cbPasswords = Check("Contraseñas");
        var checks = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = Ui.S(38), BackColor = Ui.Bg, Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(12), 0)
        };
        checks.Controls.Add(cbBookmarks);
        checks.Controls.Add(cbHistory);
        checks.Controls.Add(cbPasswords);

        var note = new Label
        {
            Dock = DockStyle.Top, Height = Ui.S(58), ForeColor = Ui.Dim, Font = Ui.Mono(9),
            Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(12), 0),
            Text = "Solo lee los datos del otro navegador; no lo modifica. Las contraseñas se guardan cifradas en la bóveda " +
                   "(se pedirá tu contraseña de Windows). Si algo falla, cierra ese navegador y repite."
        };

        void Start()
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= sources.Count) return;
            var src = sources[list.SelectedIndex];
            bool b = cbBookmarks.Checked, h = cbHistory.Checked, p = cbPasswords.Checked;
            f.Close();
            _ = RunImport(src, b, h, p);
        }

        list.DoubleClick += (s, e) => Start();

        var row = Ui.ButtonRow();
        row.Controls.Add(Ui.DialogButton("Importar", Start, primary: true));
        row.Controls.Add(Ui.DialogButton("Contraseñas desde CSV", () =>
        {
            f.Close();
            _ = ImportPasswordCsv();
        }));
        row.Controls.Add(Ui.DialogButton("Favoritos desde HTML", () =>
        {
            f.Close();
            _ = ImportBookmarksHtml();
        }));

        f.Controls.Add(list);
        f.Controls.Add(note);
        f.Controls.Add(checks);
        f.Controls.Add(Ui.DialogHeader($"Navegadores encontrados · {sources.Count}"));
        f.Controls.Add(row);
        f.ShowDialog(this);
    }

    private async Task RunImport(BrowserSource src, bool bookmarks, bool history, bool passwords)
    {
        if (!bookmarks && !history && !passwords) return;
        if (passwords && !await UnlockVault()) passwords = false;
        if (!bookmarks && !history && !passwords) return;

        Flash($"Importando de {src.Browser}...");
        ImportResult res;
        try
        {
            res = await Task.Run(() => BrowserImporter.Import(src, bookmarks, history, passwords));
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("No se pudo importar:\n\n" + ex.Message);
            return;
        }

        var lines = new List<string> { $"Origen: {src}", "" };
        try
        {
            if (bookmarks) lines.Add($"Favoritos:   {MergeBookmarks(res.Bookmarks)} nuevos  (encontrados {res.Bookmarks.Count})");
            if (history) lines.Add($"Historial:   {MergeHistory(res.History)} entradas nuevas");

            if (passwords)
            {
                if (res.Logins.Count > 0)
                {
                    var r = await SaveLogins(res.Logins);
                    lines.Add($"Contraseñas: {r.Added} nuevas · {r.Updated} actualizadas · {r.Skipped} omitidas");
                }
                else if (src.Kind == SourceKind.Chromium)
                {
                    lines.Add("Contraseñas: ninguna se pudo leer directamente");
                }

                if (res.AppBound > 0)
                {
                    lines.Add("");
                    lines.Add($"{res.AppBound} contraseñas usan el cifrado «App-Bound» de {src.Browser}, que solo");
                    lines.Add($"{src.Browser} puede descifrar. Para traerlas: en {src.Browser} ve a");
                    lines.Add("Gestor de contraseñas → Configuración → Exportar contraseñas,");
                    lines.Add("y aquí usa IMPORTAR → «Contraseñas desde CSV».");
                }
                if (res.Undecryptable > 0)
                    lines.Add($"{res.Undecryptable} contraseñas no se pudieron descifrar y se omitieron.");
            }
        }
        finally
        {
            res.ClearSecrets();
        }

        foreach (var w in res.Warnings)
        {
            lines.Add("");
            lines.Add(w);
        }

        AskSized("Importación terminada", string.Join("\n", lines), Ui.S(720), Ui.S(440), "Aceptar");
    }

    private async Task ImportPasswordCsv()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Elige el archivo CSV de contraseñas exportado",
            Filter = "Contraseñas CSV (*.csv)|*.csv|Todos los archivos (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!await UnlockVault()) return;

        string path = dlg.FileName;
        List<ImportedLogin> logins;
        try
        {
            logins = await Task.Run(() => BrowserImporter.ReadPasswordCsv(path));
        }
        catch (Exception ex)
        {
            Info("No se pudo leer el archivo:\n\n" + ex.Message);
            return;
        }

        try
        {
            var r = await SaveLogins(logins);
            int choice = Ask("Importación terminada",
                $"Contraseñas: {r.Added} nuevas · {r.Updated} actualizadas · {r.Skipped} omitidas\n" +
                "(se omiten las que no son de sitios HTTPS)\n\n" +
                "IMPORTANTE: el archivo CSV contiene tus contraseñas SIN CIFRAR.\n" +
                $"{path}\n\n¿Borrarlo ahora de forma segura?",
                "Borrar archivo", "Conservar");
            if (choice == 0)
            {
                await Task.Run(() => BrowserImporter.SecureDelete(path));
                Flash(File.Exists(path) ? "No se pudo borrar el CSV" : "CSV borrado de forma segura");
            }
        }
        finally
        {
            foreach (var l in logins) Array.Clear(l.Password);
        }
    }

    private async Task ImportBookmarksHtml()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Elige el archivo HTML de marcadores exportado",
            Filter = "Marcadores HTML (*.html;*.htm)|*.html;*.htm|Todos los archivos (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            string path = dlg.FileName;
            var items = await Task.Run(() => BrowserImporter.ReadBookmarksHtml(path));
            int added = MergeBookmarks(items);
            Info($"Favoritos: {added} nuevos (encontrados {items.Count}).");
        }
        catch (Exception ex)
        {
            Info("No se pudo leer el archivo:\n\n" + ex.Message);
        }
    }

    private async Task<(int Added, int Updated, int Skipped)> SaveLogins(List<ImportedLogin> logins)
    {
        var items = logins.Select(l => (l.Url, l.User, l.Password)).ToList();
        try
        {
            return await Task.Run(() => Shared.Vault.ImportCredentials(items));
        }
        catch (VaultLockedException)
        {
            if (!await UnlockVault()) return (0, 0, logins.Count);
            return await Task.Run(() => Shared.Vault.ImportCredentials(items));
        }
        finally
        {
            UpdateKeys();
        }
    }

    private static int MergeBookmarks(List<Item> items)
    {
        var known = new HashSet<string>(Shared.Favorites.Select(x => x.Url), StringComparer.OrdinalIgnoreCase);
        int added = 0;
        foreach (var b in items)
        {
            if (!known.Add(b.Url)) continue;
            Shared.Favorites.Add(new Item { Title = b.Title, Url = b.Url });
            added++;
        }
        if (added > 0)
        {
            Store.Save("favorites.json", Shared.Favorites);
            RefreshAllQuick();
        }
        return added;
    }

    private static int MergeHistory(List<Item> items)
    {
        // Fase 8: orden y recorte calculados en Rust (modo "on").
        if (RustCore.Active && RustImport.MergeHistory(Shared.History, items, 1000) is { } r)
        {
            if (r.Added == 0) return 0;
            var combined = Shared.History.Concat(items).ToList();
            var merged = r.Order.Select(i => combined[i]).ToList();
            Shared.History.Clear();
            Shared.History.AddRange(merged);
            Store.Save("history.json", Shared.History);
            return r.Added;
        }
        var known = new HashSet<string>(Shared.History.Select(x => x.Url), StringComparer.Ordinal);
        int added = 0;
        foreach (var h in items)
        {
            if (!known.Add(h.Url)) continue;
            Shared.History.Add(h);
            added++;
        }
        if (added > 0)
        {
            Shared.History.Sort((a, b) => b.Time.CompareTo(a.Time));
            if (Shared.History.Count > 1000) Shared.History.RemoveRange(1000, Shared.History.Count - 1000);
            Store.Save("history.json", Shared.History);
        }
        return added;
    }


    // ───────────── Escudo ─────────────

    private async Task AddGuard(BrowserTab tab)
    {
        try
        {
            var c = tab.View.CoreWebView2;
            if (c == null) return;
            if (tab.GuardScriptId != null) c.RemoveScriptToExecuteOnDocumentCreated(tab.GuardScriptId);
            tab.GuardScriptId = await c.AddScriptToExecuteOnDocumentCreatedAsync(Guard.BuildScript());
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    private async Task AddYouTube(BrowserTab tab)
    {
        try
        {
            var c = tab.View.CoreWebView2;
            if (c == null) return;
            if (tab.YtScriptId != null)
            {
                c.RemoveScriptToExecuteOnDocumentCreated(tab.YtScriptId);
                tab.YtScriptId = null;
            }
            if (Shared.Settings.YouTubeAds && !tab.IsLibrary)
                tab.YtScriptId = await c.AddScriptToExecuteOnDocumentCreatedAsync(YouTube.Script());
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    internal async Task RefreshGuards(bool reloadCurrent)
    {
        foreach (var t in _tabs.ToList())
        {
            await AddGuard(t);
            await AddYouTube(t);
        }
        if (reloadCurrent) _current?.View.CoreWebView2?.Reload();
    }

    private void ShowShield()
    {
        string? host = CurrentHost();
        bool off = host != null && IsShieldOff(host);
        string listInfo = Shield.ExtraCount > 0
            ? $"{Shield.ExtraCount:N0} dominios (actualizada {Shield.ListDate:dd/MM/yyyy})"
            : "sin descargar todavía";
        string updated = AdLists.LastUpdate is DateTime d ? d.ToString("dd/MM/yyyy") : "nunca";

        var actions = ShieldActions(host, off);
        int r = AskSized("Escudo", string.Join("\n", new[]
        {
            $"Bloqueados en esta sesión:  {Shared.Blocked:N0}",
            host == null ? "" : $"Este sitio ({host}):          {(off ? "ESCUDO DESACTIVADO" : "protegido")}",
            "",
            "Motor de bloqueo (listas de Brave: EasyList, EasyPrivacy, uBlock Origin, Brave):",
            $"  {(Shared.Settings.ListEngine ? "activo" : "DESACTIVADO")} · {AdLists.Status}",
            $"  listas actualizadas: {updated}   ·   tus reglas: {AdLists.MyFile}",
            $"  reglas omitidas (no compatibles): {AdLists.Engine?.SkippedSummary() ?? "sin motor"}",
            $"  lista de dominios integrada: {Shield.BuiltInCount} + {listInfo}",
            "",
            "Activo:",
            "· Bloqueo de red por reglas, ocultado de anuncios en la página y scriptlets",
            $"· Anti-anuncios de YouTube: {(Shared.Settings.YouTubeAds ? "activo" : "desactivado")} · {Shared.YtAds:N0} eliminados u omitidos",
            $"· Prevención de rastreo: {(Compat.NeedsRelaxedTracking(host) ? "EQUILIBRADA en este sitio (compatibilidad)" : "estricta")} · cookies de terceros bloqueadas",
            "· Limpieza de parámetros de seguimiento (utm_, fbclid, gclid...)",
            $"· Solo HTTPS: {(Shared.Settings.HttpsOnly ? "activado" : "desactivado")}",
            "· Global Privacy Control · WebRTC sin IP local · dispositivos y permisos ocultos",
            $"· Anti-huella: {(!Shared.Settings.FingerprintProtection ? "desactivado" : Guard.IsFingerprintOff(host) ? "desactivado en este sitio" : "activo")}",
            $"· DNS cifrado: {Net.DnsStatus}",
            $"· Túnel: {(Net.TunnelActive ? Tunnel.Status : "desactivado")}",
            $"· Ventanas emergentes bloqueadas: {Shared.PopupsBlocked}" +
            (Shared.Settings.PopupAllowedSites.Count > 0 ? $" (permitidas en {Shared.Settings.PopupAllowedSites.Count} sitios)" : ""),
            $"· Escudo de descargas: {(Shared.Settings.DownloadShield == "strict" ? "ESTRICTO" : Shared.Settings.DownloadShield == "ask" ? "preguntar solo riesgosas" : "desactivado")}" +
            (Shared.Settings.DownloadAllowedSites.Count > 0 ? $" · {Shared.Settings.DownloadAllowedSites.Count} sitios permitidos" : "")
        }), Math.Min(Ui.S(1320), Screen.FromControl(this).WorkingArea.Width - Ui.S(40)), Ui.S(700), actions.Select(a => a.Label).ToArray());

        if (r < 0 || r >= actions.Count) return;
        switch (actions[r].Key)
        {
            case "lists": _ = UpdateShieldList(true); break;
            case "custom":
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", "\"" + AdLists.MyFile + "\"") { UseShellExecute = true }); }
                catch (Exception ex) { Program.Log(ex); Flash("No se pudo abrir el archivo"); }
                break;
            case "site":
                if (host == null) break;
                if (off)
                    Shared.Settings.ShieldOff.RemoveAll(h => host == h || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
                else
                    Shared.Settings.ShieldOff.Add(host);
                Store.Save("settings.json", Shared.Settings);
                _current?.View.CoreWebView2?.Reload();
                Flash(off ? "Escudo activado en " + host : "Escudo desactivado en " + host);
                break;
            case "downloads":
                Shared.Settings.DownloadShield = Shared.Settings.DownloadShield == "strict" ? "ask" : Shared.Settings.DownloadShield == "ask" ? "off" : "strict";
                Store.Save("settings.json", Shared.Settings);
                Flash("Escudo de descargas: " + Shared.Settings.DownloadShield.ToUpperInvariant());
                break;
            case "downloadsite":
                if (host == null) break;
                bool da = Shared.Settings.DownloadAllowedSites.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
                if (da) Shared.Settings.DownloadAllowedSites.RemoveAll(h => host.Equals(h, StringComparison.OrdinalIgnoreCase)); else Shared.Settings.DownloadAllowedSites.Add(host);
                Store.Save("settings.json", Shared.Settings);
                ShieldLog.Add(da ? "Sitio revocado" : "Sitio autorizado", host, "", "");
                Flash(da ? "Descargas automáticas bloqueadas en " + host : "Descargas permitidas en " + host);
                break;
            case "engine":
                Shared.Settings.ListEngine = !Shared.Settings.ListEngine;
                Store.Save("settings.json", Shared.Settings);
                _current?.View.CoreWebView2?.Reload();
                Flash(Shared.Settings.ListEngine ? "Motor de bloqueo activado" : "Motor de bloqueo desactivado");
                break;
            case "https":
                Shared.Settings.HttpsOnly = !Shared.Settings.HttpsOnly;
                Store.Save("settings.json", Shared.Settings);
                Flash(Shared.Settings.HttpsOnly ? "Solo HTTPS activado" : "Solo HTTPS desactivado");
                break;
            case "fp": ToggleFingerprintHere(); break;
            case "track":
                if (host == null) break;
                if (Compat.IsBuiltin(host))
                {
                    Flash("Este sitio ya viene con rastreo equilibrado");
                    break;
                }
                if (Compat.NeedsRelaxedTracking(host))
                    Shared.Settings.CompatSites.RemoveAll(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                                                              host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
                else
                    Shared.Settings.CompatSites.Add(host);
                Store.Save("settings.json", Shared.Settings);
                RefreshTrackingLevels();
                _current?.View.CoreWebView2?.Reload();
                Flash(Compat.NeedsRelaxedTracking(host) ? "Rastreo equilibrado en " + host : "Rastreo estricto en " + host);
                break;
            case "yt":
                Shared.Settings.YouTubeAds = !Shared.Settings.YouTubeAds;
                Store.Save("settings.json", Shared.Settings);
                foreach (var w in Shared.Windows.ToList()) _ = w.RefreshGuards(w == this);
                Flash(Shared.Settings.YouTubeAds ? "Anti-anuncios de YouTube activado" : "Anti-anuncios de YouTube desactivado");
                break;
            case "popups":
                Shared.Settings.PopupAllowedSites.Clear();
                Store.Save("settings.json", Shared.Settings);
                Flash("Emergentes bloqueadas en todos los sitios");
                break;
        }
    }

    private List<(string Key, string Label)> ShieldActions(string? host, bool off)
    {
        var list = new List<(string, string)>
        {
            ("close", "Cerrar"),
            ("lists", "Actualizar listas"),
            ("custom", "Mis filtros")
        };
        if (host != null) list.Add(("site", off ? "Activar en este sitio" : "Desactivar en este sitio"));
        list.Add(("downloads", "Descargas: " + (Shared.Settings.DownloadShield == "strict" ? "ESTRICTO" : Shared.Settings.DownloadShield == "ask" ? "RIESGOSAS" : "LIBRE")));
        if (host != null) list.Add(("downloadsite", Shared.Settings.DownloadAllowedSites.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)) ? "Descargas: bloquear aquí" : "Descargas: permitir aquí"));
        list.Add(("engine", Shared.Settings.ListEngine ? "Motor: SÍ" : "Motor: NO"));
        list.Add(("https", Shared.Settings.HttpsOnly ? "HTTPS: SÍ" : "HTTPS: NO"));
        if (host != null) list.Add(("fp", Guard.IsFingerprintOff(host) ? "Huella: activar aquí" : "Huella: desactivar aquí"));
        if (host != null) list.Add(("track", Compat.NeedsRelaxedTracking(host) ? "Rastreo: estricto" : "Rastreo: relajar"));
        list.Add(("yt", Shared.Settings.YouTubeAds ? "YouTube: SÍ" : "YouTube: NO"));
        if (Shared.Settings.PopupAllowedSites.Count > 0) list.Add(("popups", "Quitar emergentes"));
        return list;
    }

    private string? CurrentHost()
    {
        string? src = _current?.View.CoreWebView2?.Source;
        if (StartPage.IsStartPage(src) || LibHost.IsLibraryUrl(src) || !Uri.TryCreate(src, UriKind.Absolute, out var u)) return null;
        return u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
    }

    private void ToggleFingerprintHere()
    {
        string? host = CurrentHost();
        if (host == null) return;
        if (Guard.IsFingerprintOff(host))
            Shared.Settings.FingerprintOff.RemoveAll(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                                                         host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
        else
            Shared.Settings.FingerprintOff.Add(host);
        Store.Save("settings.json", Shared.Settings);
        foreach (var w in Shared.Windows.ToList()) _ = w.RefreshGuards(w == this);
        Flash(Guard.IsFingerprintOff(host) ? "Anti-huella desactivado en " + host : "Anti-huella activado en " + host);
    }

    private async Task UpdateShieldList(bool force)
    {
        try
        {
            bool updated = false;
            try { updated = await Task.Run(() => Shield.UpdateAsync(force)); } catch (Exception ex) { Program.Log(ex); }
            int lists = await AdLists.UpdateAsync(force);
            if (force && lists == 0) await Task.Run(AdLists.Reload);
            if (force) Flash(lists > 0 ? $"Escudo: {lists} listas actualizadas" : "Escudo: listas recargadas");
            else if (updated || lists > 0) Flash($"Escudo: {AdLists.Status}");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            if (force) Flash("No se pudo descargar la lista");
        }
    }

    private void UpdateKeys()
    {
        if (!_isPrivate && !Shared.Vault.IsUnlocked)
        {
            _keysHere = 0;
            _keysText = "Llaves (bloqueadas)";
            _keysGood = false;
            UpdatePerf();
            return;
        }

        int n = 0;
        try
        {
            string? src = _current?.View.CoreWebView2?.Source;
            if (!_isPrivate && src != null && Shared.Vault.IsUnlocked && OriginNormalizer.TryNormalize(src, out _, out _))
                n = Shared.Vault.FindForOrigin(src).Count;
        }
        catch
        {
        }

        _keysHere = n;
        _keysText = n > 0 ? $"Llaves ({n} en este sitio)" : "Llaves";
        _keysGood = n > 0;
        UpdatePerf();
    }

    // ═════════════════════════ Motor adaptativo ═════════════════════════

    private int ActiveTabCount => _tabs.Count(t => !t.Suspended);

    private void Tick()
    {
        if (_pendingPopup == null && !_flashTimer.Enabled) UpdateLock();
        if (_isPrimary)
        {
            int active = Shared.Windows.Sum(w => w.ActiveTabCount);
            Shared.Engine.Tick(Form.ActiveForm is BrowserForm, active);
            var policy = AdaptiveEngine.PolicyFor(Shared.Engine.Current);
            foreach (var w in Shared.Windows.ToList()) w.ApplyPolicy(policy);
        }
        UpdatePerf();
    }

    private static string? TabHost(BrowserTab t)
    {
        string? src = t.LazyUrl ?? t.View.CoreWebView2?.Source;
        if (!Uri.TryCreate(src, UriKind.Absolute, out var u)) return null;
        return u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
    }

    private static bool IsNoSleep(BrowserTab t)
    {
        string? h = TabHost(t);
        return h != null && Shared.Settings.NoSleepSites.Any(x => h.Equals(x, StringComparison.OrdinalIgnoreCase) || h.EndsWith("." + x, StringComparison.OrdinalIgnoreCase));
    }

    internal void ApplyPolicy(ProfilePolicy policy)
    {
        var now = DateTime.UtcNow;
        int userSleep = Shared.Settings.SleepAfterMinutes;
        // El ajuste manual manda, salvo en protección del sistema (RAM crítica), donde se usa el perfil.
        var sleepAfter = userSleep > 0 && Shared.Engine.Current != PerfProfile.Emergencia ? TimeSpan.FromMinutes(userSleep) : policy.SuspendAfter;
        var background = _tabs
            .Where(t => t != _current && !t.Suspended && t.View.CoreWebView2 != null)
            .OrderBy(t => t.LastActive)
            .ToList();

        int remaining = background.Count;
        int allowed = Math.Max(0, policy.MaxActiveTabs - 1);

        foreach (var t in background)
        {
            var c = t.View.CoreWebView2;
            bool protectedTab = t.Pinned || t.PipActive || t.MediaGranted || c.IsDocumentPlayingAudio || IsNoSleep(t);
            if (protectedTab) continue;
            if (policy.LowMemoryInBackground)
                c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;

            if (now - t.LastActive >= sleepAfter || remaining > allowed)
            {
                remaining--;
                _ = SuspendTab(t);
            }
        }

        // Segunda etapa: las pestañas que llevan tiempo dormidas liberan la memoria de su página.
        int discard = Shared.Settings.DiscardAfterMinutes;
        if (discard > 0)
        {
            var limit = Shared.Engine.Current == PerfProfile.Emergencia ? TimeSpan.FromMinutes(Math.Min(discard, 5)) : TimeSpan.FromMinutes(discard);
            foreach (var t in _tabs.Where(t => t != _current && t.Suspended && !t.Discarded && !t.IsLibrary && t.View.CoreWebView2 != null).ToList())
            {
                if (t.Pinned || t.PipActive || t.MediaGranted || IsNoSleep(t)) continue;
                if (t.SuspendedAt != DateTime.MinValue && now - t.SuspendedAt >= limit) _ = DiscardTab(t);
            }
        }
    }

    private async Task SuspendTab(BrowserTab t)
    {
        try
        {
            if (t == _current || t.View.IsDisposed || t.View.CoreWebView2 == null) return;
            t.View.Visible = false;
            bool ok = await t.View.CoreWebView2.TrySuspendAsync();
            if (t == _current) return;
            if (ok)
            {
                t.Suspended = true;
                t.SuspendedAt = DateTime.UtcNow;
                UpdateHeader(t);
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    /// <summary>V78 · Libera la página de una pestaña dormida: guarda dirección y posición y carga una página vacía.
    /// El historial se conserva; al abrirla vuelve atrás a la página original.</summary>
    private async Task DiscardTab(BrowserTab t)
    {
        try
        {
            var c = t.View.CoreWebView2;
            if (t == _current || c == null || t.Discarded || t.View.IsDisposed) return;
            string? src = c.Source;
            if (string.IsNullOrEmpty(src) || src.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                StartPage.IsStartPage(src) || LibHost.IsLibraryUrl(src)) return;
            try { c.Resume(); } catch { }
            double y = 0;
            try
            {
                string r = await c.ExecuteScriptAsync("Math.round(window.scrollY||0)");
                double.TryParse(r, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out y);
            }
            catch { }
            if (t == _current) return;
            t.DiscardedScroll = y;
            t.LazyUrl = src;
            string keepTitle = t.Title;
            if (string.IsNullOrWhiteSpace(keepTitle) || keepTitle.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            {
                try { keepTitle = new Uri(src).Host; } catch { keepTitle = src; }
            }
            t.DiscardedTitle = keepTitle;
            t.Title = keepTitle;
            t.Discarded = true;
            c.Navigate("about:blank");
            t.Title = t.DiscardedTitle;
            UpdateHeader(t);
            await Task.Delay(1500);
            if (t != _current && t.Discarded && t.View.CoreWebView2 != null)
            {
                try { await t.View.CoreWebView2.TrySuspendAsync(); } catch { }
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    private void RestoreDiscarded(BrowserTab tab)
    {
        var c = tab.View.CoreWebView2;
        string? url = tab.LazyUrl;
        double y = tab.DiscardedScroll;
        string savedTitle = tab.DiscardedTitle;
        tab.Discarded = false;
        tab.LazyUrl = null;
        if (!string.IsNullOrWhiteSpace(savedTitle)) tab.Title = savedTitle;
        tab.DiscardedTitle = "";
        if (c == null || url == null) return;
        try { c.Resume(); } catch { }
        void Done(object? o, CoreWebView2NavigationCompletedEventArgs e)
        {
            c.NavigationCompleted -= Done;
            if (y > 0)
                _ = c.ExecuteScriptAsync("setTimeout(function(){if((window.scrollY||0)<10)window.scrollTo(0," +
                    y.ToString(System.Globalization.CultureInfo.InvariantCulture) + ");},500)");
        }
        c.NavigationCompleted += Done;
        try
        {
            if (c.CanGoBack && (c.Source ?? "").StartsWith("about:", StringComparison.OrdinalIgnoreCase)) c.GoBack();
            else c.Navigate(url);
        }
        catch (Exception ex)
        {
            c.NavigationCompleted -= Done;
            Program.Log(ex);
            try { c.Navigate(url); } catch { }
        }
    }

    private static (string Face, string Phrase) Mood(PerfProfile p) => p switch
    {
        PerfProfile.AltoRendimiento => ("( ^_^ )", "Todo en orden.\nSolo estoy facilitando tu navegación."),
        PerfProfile.Rendimiento => ("( ^-^ )", "Solo estoy facilitando\ntu navegación."),
        PerfProfile.Equilibrado => ("( o_o )", "Equilibrando consumo\ny fluidez."),
        PerfProfile.Ahorro => ("( -_- )", "Ahorrando recursos\npor ti."),
        PerfProfile.UltraLigero => ("( ._. )", "El equipo va justo.\nDuermo pestañas."),
        _ => ("( >_< )", "Protegiendo tu sistema.\nRAM en nivel crítico.")
    };

    private void UpdatePerf()
    {
        var engine = Shared.Engine;
        var snap = engine.Last;
        var mood = Mood(engine.Current);

        _lblFace.Text = mood.Face;
        _lblFace.ForeColor = engine.Current == PerfProfile.Emergencia ? Ui.Bad : Ui.Fg;
        _lblPhrase.Text = mood.Phrase;

        string manual = engine.Manual is PerfProfile m ? AdaptiveEngine.Name(m) : "Automático";
        _btnProfile.Text = manual.ToUpperInvariant() + "  v";

        int suspended = _tabs.Count(t => t.Suspended);
        string nl = Environment.NewLine;
        _lblStats.Text =
            $"PERFIL    {AdaptiveEngine.Name(engine.Current).ToUpperInvariant()}{nl}" +
            $"CPU       {snap.CpuPercent:0}%{nl}" +
            $"RAM       {snap.RamUsedPercent:0}%{nl}" +
            $"PESTAÑAS  {_tabs.Count} · {suspended} dormidas · {_tabs.Count(t => t.Discarded)} liberadas{nl}" +
            $"ESCUDO    {Shared.Blocked} bloqueados{nl}" +
            $"LLAVES    {_keysHere} en este sitio";
    }

    private void ShowProfileMenu()
    {
        var menu = PrepareMenu(Ui.Menu());
        var engine = Shared.Engine;
        menu.Items.Add(Ui.MenuItem("Automático (recomendado)", () => SetProfile(null), engine.Manual == null));
        menu.Items.Add(new ToolStripSeparator());
        for (int p = (int)PerfProfile.UltraLigero; p <= (int)PerfProfile.AltoRendimiento; p++)
        {
            var profile = (PerfProfile)p;
            menu.Items.Add(Ui.MenuItem(AdaptiveEngine.Name(profile), () => SetProfile(profile), engine.Manual == profile));
        }
        menu.Items.Add(new ToolStripSeparator());

        var sleep = new ToolStripMenuItem("Dormir pestañas tras…") { ForeColor = Ui.Fg };
        foreach (var (min, label) in new[] { (0, "Según el perfil (automático)"), (2, "2 minutos"), (5, "5 minutos"), (10, "10 minutos"), (30, "30 minutos"), (60, "1 hora") })
        {
            int v = min;
            sleep.DropDownItems.Add(Ui.MenuItem(label, () => { Shared.Settings.SleepAfterMinutes = v; Store.Save("settings.json", Shared.Settings); Flash("Dormir pestañas: " + label); }, Shared.Settings.SleepAfterMinutes == v));
        }
        menu.Items.Add(sleep);

        var free = new ToolStripMenuItem("Liberar memoria de las dormidas tras…") { ForeColor = Ui.Fg };
        foreach (var (min, label) in new[] { (0, "Nunca"), (10, "10 minutos"), (30, "30 minutos"), (60, "1 hora"), (180, "3 horas") })
        {
            int v = min;
            free.DropDownItems.Add(Ui.MenuItem(label, () => { Shared.Settings.DiscardAfterMinutes = v; Store.Save("settings.json", Shared.Settings); Flash("Liberar memoria: " + label); }, Shared.Settings.DiscardAfterMinutes == v));
        }
        menu.Items.Add(free);

        string? host = CurrentHost();
        if (host != null)
        {
            bool ns = Shared.Settings.NoSleepSites.Any(x => host.Equals(x, StringComparison.OrdinalIgnoreCase));
            menu.Items.Add(Ui.MenuItem(ns ? "Permitir dormir " + host : "No dormir nunca " + host, () =>
            {
                if (ns) Shared.Settings.NoSleepSites.RemoveAll(x => host.Equals(x, StringComparison.OrdinalIgnoreCase));
                else Shared.Settings.NoSleepSites.Add(host);
                Store.Save("settings.json", Shared.Settings);
                Flash(ns ? host + " podrá dormirse" : host + " no se dormirá");
            }, ns));
        }
        if (Shared.Settings.NoSleepSites.Count > 0)
        {
            var list = new ToolStripMenuItem($"Sitios que no se duermen ({Shared.Settings.NoSleepSites.Count})") { ForeColor = Ui.Fg };
            foreach (var site in Shared.Settings.NoSleepSites.ToList())
            {
                string sv = site;
                list.DropDownItems.Add(Ui.MenuItem("Quitar " + sv, () => { Shared.Settings.NoSleepSites.RemoveAll(x => x.Equals(sv, StringComparison.OrdinalIgnoreCase)); Store.Save("settings.json", Shared.Settings); }));
            }
            menu.Items.Add(list);
        }
        // Mantener el desplegable dentro del monitor donde está Zhaitos.
        // Primero se mide sin mostrarlo; luego se convierte la posición segura a coordenadas del botón.
        Size menuSize = menu.GetPreferredSize(Size.Empty);
        Rectangle work = Screen.FromControl(this).WorkingArea;
        Point below = _btnProfile.PointToScreen(new Point(0, _btnProfile.Height));
        int margin = Ui.S(8);
        Rectangle desired = new Rectangle(below, menuSize);
        if (desired.Bottom > work.Bottom - margin)
            desired.Y = _btnProfile.PointToScreen(Point.Empty).Y - menuSize.Height;
        Rectangle safeMenu = ClampToWorkingArea(desired, Screen.FromControl(this), margin);
        Point local = _btnProfile.PointToClient(safeMenu.Location);
        menu.Show(_btnProfile, local, ToolStripDropDownDirection.Default);
    }

    private static void SetProfile(PerfProfile? profile)
    {
        Shared.Engine.Manual = profile;
        Shared.Engine.ApplyManualNow();
        Shared.Settings.ManualProfile = profile?.ToString();
        Store.Save("settings.json", Shared.Settings);
        foreach (var w in Shared.Windows.ToList()) w.UpdatePerf();
    }

    private void ShowPerformance()
    {
        var engine = Shared.Engine;
        var snap = engine.Last;

        string energy = snap.OnBattery ? $"batería {snap.BatteryPercent}%" : "corriente";
        Info(string.Join("\n", new[]
        {
            $"Hardware:        {engine.HardwareSummary}",
            $"Perfil máximo:   {AdaptiveEngine.Name(engine.MaxProfile)}",
            $"Perfil actual:   {AdaptiveEngine.Name(engine.Current)} {(engine.Manual != null ? "(manual)" : "(automático)")}",
            "",
            $"CPU {snap.CpuPercent:0}%   RAM {snap.RamUsedPercent:0}%   Presión {snap.Pressure}/100",
            $"RAM libre {snap.AvailRam / 1073741824.0:0.0} GB de {snap.TotalRam / 1073741824.0:0.0} GB · {energy}",
            "",
            "El perfil se elige en la columna derecha. La protección del sistema",
            "se activa sola si la RAM llega a niveles críticos."
        }), "Rendimiento", Ui.S(640), Ui.S(380));
    }

    // ═════════════════════════ Navegación, favoritos, historial ═════════════════════════

    private string Normalize(string input)
    {
        string s = (input ?? "").Trim();
        if (s.Length == 0) return Shared.Settings.Home;
        if (s.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return s;
        if (Uri.TryCreate(s, UriKind.Absolute, out var a) && (a.Scheme == Uri.UriSchemeHttp || a.Scheme == Uri.UriSchemeHttps))
            return a.AbsoluteUri;
        if (Uri.TryCreate(s, UriKind.Absolute, out var f) && f.IsFile &&
            (f.LocalPath.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || f.LocalPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase)))
            return f.AbsoluteUri;
        if (!s.Contains('.') || s.Any(char.IsWhiteSpace))
            return Shared.Settings.SearchEngine + Uri.EscapeDataString(s);
        return "https://" + s;
    }

    private IEnumerable<OmniboxSuggestion> BuildOmniboxSuggestions()
    {
        foreach (var t in _tabs)
        {
            string url = t.View.Source?.ToString() ?? t.LazyUrl ?? "";
            if (url.Length > 0) yield return new OmniboxSuggestion(t.Header.Text.Trim(), url, "tab", 95);
        }
        foreach (var x in Shared.Favorites.Take(300))
            if (!string.IsNullOrWhiteSpace(x.Url)) yield return new OmniboxSuggestion(x.Title, x.Url, "favorite", 90);
        int rank = 85;
        foreach (var x in Shared.History.Take(700))
        {
            if (!string.IsNullOrWhiteSpace(x.Url)) yield return new OmniboxSuggestion(x.Title, x.Url, "history", Math.Max(40, rank));
            if (rank > 40) rank--;
        }
    }

    private void Navigate(string input)
    {
        var tab = _current;
        var c = tab?.View.CoreWebView2;
        if (tab == null || c == null) return;
        string url;
        try { url = Normalize(input); }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("Dirección no válida.");
            return;
        }
        _ = NavigateAsync(tab, c, url);
    }

    /// <summary>
    /// Antes de pedir la página (cuando todavía no hay ninguna petición en vuelo) se deja listo el nivel de rastreo
    /// y las listas del sitio. Espera como mucho 1,5 s y siempre navega después.
    /// </summary>
    private async Task NavigateAsync(BrowserTab tab, CoreWebView2 c, string url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url) || url.Length > 8192) throw new UriFormatException("Dirección vacía o demasiado larga");
            string target = Normalize(url.Trim());
            if (!Uri.TryCreate(target, UriKind.Absolute, out var finalUri) || !Shield.AllowedScheme(target))
                throw new UriFormatException("Esquema o dirección no permitida");

            if ((finalUri.Scheme == Uri.UriSchemeHttp || finalUri.Scheme == Uri.UriSchemeHttps) &&
                !StartPage.IsStartPage(target) && !LibHost.IsLibraryUrl(target))
            {
                tab.WatchRetried = false;
                tab.SafeNav = false;
                RefreshTrackingLevels(tab, finalUri.Host);

                var engine = Shared.Settings.ListEngine ? AdLists.Engine : null;
                string host = finalUri.Host.ToLowerInvariant();
                bool want = !IsShieldOff(host) && engine != null && engine.HasScriptlets(host);
                if (want || tab.ScriptletId != null) await RegisterScriptletsAsync(tab, host, want ? engine : null);
            }

            if (tab.View.IsDisposed) return;
            c.Navigate(target);
            tab.View.Focus();
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("Dirección no válida.");
        }
    }

    private void UpdateLock() => UpdateLockCore();

    private void UpdateLockCore()
    {
        string s = _current?.View.CoreWebView2?.Source ?? "";
        if (StartPage.IsStartPage(s))
        {
            _lblLock.Text = "INICIO · PÁGINA LOCAL";
            _lblLock.ForeColor = Ui.Dim;
        }
        else if (LibHost.IsLibraryUrl(s))
        {
            _lblLock.Text = "BIBLIOTECA · LOCAL";
            _lblLock.ForeColor = Ui.Accent;
        }
        else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            _lblLock.Text = "HTTPS  ·  CONEXIÓN SEGURA";
            _lblLock.ForeColor = Ui.Good;
        }
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            _lblLock.Text = "HTTP  ·  NO SEGURO — NO ESCRIBAS CONTRASEÑAS";
            _lblLock.ForeColor = Ui.Bad;
        }
        else
        {
            _lblLock.Text = "";
        }
    }

    // ───────────── Bloqueo de ventanas emergentes ─────────────

    private string? _pendingPopup;
    private string? _pendingPopupSite;

    // ───────────── Biblioteca integrada ─────────────

    private (SiteRule Rule, string Title, string Number, string Url)? _pendingDetect;
    private string _lastDetectKey = "";

    /// <summary>Abre la Biblioteca en una pestaña propia (o vuelve a ella si ya está abierta).</summary>
    internal void OpenLibrary()
    {
        var existing = _tabs.FirstOrDefault(t => t.IsLibrary);
        if (existing != null)
        {
            SelectTab(existing);
            return;
        }
        NewTab(LibHost.Url);
    }

    /// <summary>La Biblioteca abre las webs oficiales en una pestaña de este mismo navegador (con su escudo).</summary>
    /// <summary>
    /// Abre un enlace de la Biblioteca. Con sameTab (la pestaña de la Biblioteca) navega en esa misma pestaña;
    /// con Atrás (Alt+Izq) se vuelve a la Biblioteca. Sin sameTab abre una pestaña nueva.
    /// </summary>
    internal void OpenFromLibrary(string url, CoreWebView2? sameTab = null)
    {
        if (!Shield.AllowedScheme(url) || LibHost.IsLibraryUrl(url)) return;
        var tab = sameTab == null ? null : _tabs.FirstOrDefault(t => t.View.CoreWebView2 == sameTab);
        if (tab?.View.CoreWebView2 == null)
        {
            NewTab(url);
            return;
        }
        RendererBackend.Current.Navigate(tab.View, Normalize(url));
    }

    private async Task AddDetector(BrowserTab tab)
    {
        if (_isPrivate) return;
        try
        {
            var c = tab.View.CoreWebView2;
            if (c == null) return;
            if (tab.DetectScriptId != null)
            {
                c.RemoveScriptToExecuteOnDocumentCreated(tab.DetectScriptId);
                tab.DetectScriptId = null;
            }
            string? script = LibHost.DetectorScript();
            if (script != null) tab.DetectScriptId = await c.AddScriptToExecuteOnDocumentCreatedAsync(script);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    internal async Task RefreshDetectors()
    {
        foreach (var t in _tabs.ToList()) await AddDetector(t);
    }

    /// <summary>La regla del usuario encontró título y número en la página abierta: se ofrece marcar el progreso.</summary>
    internal void OnDetected(SiteRule rule, string title, string number, string url)
    {
        string key = rule.Id + "|" + title + "|" + number;
        if (key == _lastDetectKey) return;
        _lastDetectKey = key;

        bool manga = rule.Kind == "manga";
        string unit = manga ? "CAP." : "EP.";
        if (rule.Auto)
        {
            LibHost.Confirm(rule, title, number, url);
            Flash($"{title} · {unit} {number} guardado en la Biblioteca");
            return;
        }

        _pendingPopup = null;
        _pendingDetect = (rule, title, number, url);
        _lblLock.Text = $"DETECTADO: {title} · {unit} {number} · CLIC PARA MARCAR".ToUpperInvariant();
        _lblLock.ForeColor = Ui.Accent;
        _lblLock.Cursor = Cursors.Hand;
        _flashTimer.Stop();
        _flashTimer.Interval = 12000;
        _flashTimer.Start();
    }

    private void OnLockClick()
    {
        if (_pendingDetect is { } d)
        {
            _pendingDetect = null;
            _flashTimer.Stop();
            _flashTimer.Interval = 2200;
            _lblLock.Cursor = Cursors.Default;
            UpdateLock();

            bool manga = d.Rule.Kind == "manga";
            int r = Ask("Biblioteca",
                $"Detectado en {d.Rule.Name}:\n\n{d.Title}\n{(manga ? "Capítulo" : "Episodio")} {d.Number}\n\n" +
                $"¿Marcar como {(manga ? "leído" : "visto")} en tu Biblioteca?",
                "Marcar", "Ahora no");
            if (r == 0)
            {
                LibHost.Confirm(d.Rule, d.Title, d.Number, d.Url);
                Flash("Progreso guardado en la Biblioteca");
            }
            return;
        }
        OpenPendingPopup();
    }

    /// <summary>Prueba una regla contra una pestaña ya abierta de ese sitio. Solo lee título y número.</summary>
    // V47 · Renderizador oculto para la Biblioteca: carga páginas con JavaScript (como un navegador real)
    // y devuelve su HTML final, para fuentes que no sirven el catálogo en HTML estático.
    private WebView2? _renderView;
    private readonly SemaphoreSlim _renderGate = new(1, 1);

    private async Task<CoreWebView2> EnsureRenderViewAsync()
    {
        if (_renderView == null || _renderView.IsDisposed)
        {
            var v = new WebView2 { Size = new System.Drawing.Size(1280, 1600), Location = new System.Drawing.Point(-6000, -6000), TabStop = false };
            Controls.Add(v);
            v.SendToBack();
            var env = await EngineHost.GetAsync();
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = "Principal";
            await v.EnsureCoreWebView2Async(env, options);
            v.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
            v.CoreWebView2.Settings.IsStatusBarEnabled = false;
            v.CoreWebView2.NewWindowRequested += (o, ev) => ev.Handled = true;
            _renderView = v;
        }
        return _renderView.CoreWebView2;
    }

    /// <summary>V50 · Hace la petición DESDE una página real del sitio (misma red, DNS, cookies y verificación
    /// anti-bot del navegador). Se usa cuando la conexión directa de la Biblioteca falla.</summary>
    internal async Task<JsonObject> FetchInPageAsync(string pageUrl, string url, bool binary, string? postBody = null, string? contentType = null)
    {
        await _renderGate.WaitAsync();
        try
        {
            var core = await EnsureRenderViewAsync();
            var want = new Uri(pageUrl);
            Uri.TryCreate(core.Source, UriKind.Absolute, out var cur);
            if (cur == null || cur.Host != want.Host)
            {
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnDone(object? o, CoreWebView2NavigationCompletedEventArgs ev) => done.TrySetResult(ev.IsSuccess);
                core.NavigationCompleted += OnDone;
                try { core.Navigate(want.Scheme + "://" + want.Host + "/"); await Task.WhenAny(done.Task, Task.Delay(25000)); }
                finally { core.NavigationCompleted -= OnDone; }
                await Task.Delay(1200);
            }
            string js = "(async()=>{const o={credentials:'include'};" +
                (postBody != null ? "o.method='POST';o.body=" + JsonSerializer.Serialize(postBody) + ";o.headers={'Content-Type':" + JsonSerializer.Serialize(contentType ?? "application/x-www-form-urlencoded") + ",'X-Requested-With':'XMLHttpRequest'};" : "") +
                "const r=await fetch(" + JsonSerializer.Serialize(url) + ",o);" +
                (binary
                    ? "const b=new Uint8Array(await r.arrayBuffer());let s='';for(let i=0;i<b.length;i+=32768)s+=String.fromCharCode.apply(null,b.subarray(i,i+32768));return JSON.stringify({status:r.status,type:r.headers.get('content-type')||'',body:btoa(s)});"
                    : "return JSON.stringify({status:r.status,type:r.headers.get('content-type')||'',body:await r.text(),url:r.url});") +
                "})()";
            var args = new JsonObject { ["expression"] = js, ["awaitPromise"] = true, ["returnByValue"] = true };
            string raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", args.ToJsonString());
            var res = JsonNode.Parse(raw);
            var ex = res?["exceptionDetails"];
            if (ex != null) throw new InvalidOperationException("La página no pudo descargar el recurso: " + (ex["exception"]?["description"]?.ToString() ?? ex["text"]?.ToString()));
            string val = res?["result"]?["value"]?.ToString() ?? "{}";
            return JsonNode.Parse(val)!.AsObject();
        }
        finally
        {
            _renderGate.Release();
        }
    }

    internal async Task<JsonObject> RenderHtmlAsync(string url, int waitMs)
    {
        await _renderGate.WaitAsync();
        try
        {
            var core = await EnsureRenderViewAsync();
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnDone(object? o, CoreWebView2NavigationCompletedEventArgs ev) => done.TrySetResult(ev.IsSuccess);
            core.NavigationCompleted += OnDone;
            try
            {
                core.Navigate(url);
                await Task.WhenAny(done.Task, Task.Delay(25000));
            }
            finally
            {
                core.NavigationCompleted -= OnDone;
            }

            const string grab = "(function(){try{window.scrollBy(0,Math.max(3000,innerHeight*4));document.querySelectorAll('img[loading=lazy]').forEach(function(i){i.loading='eager';});}catch(e){}" +
                "return JSON.stringify({h:document.documentElement?document.documentElement.outerHTML:'',y:window.scrollY,b:(window.scrollY+window.innerHeight)>=(document.documentElement.scrollHeight-32)});})()";
            string html = "";
            int lastLen = -1, stable = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < Math.Clamp(waitMs, 2000, 30000))
            {
                await Task.Delay(800);
                string raw = await core.ExecuteScriptAsync(grab);
                string payload = JsonSerializer.Deserialize<string>(raw) ?? "{}";
                var snap = JsonNode.Parse(payload)?.AsObject();
                html = snap?["h"]?.ToString() ?? "";
                bool bottom = snap?["b"]?.GetValue<bool>() ?? false;
                if (bottom && html.Length > 3000 && Math.Abs(html.Length - lastLen) < 50) { if (++stable >= 3) break; }
                else stable = 0;
                lastLen = html.Length;
            }
            string final = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("location.href")) ?? url;
            var res = new JsonArray();
            try
            {
                const string probe = "JSON.stringify(performance.getEntriesByType('resource').filter(function(e){return e.initiatorType==='fetch'||e.initiatorType==='xmlhttprequest'||e.name.indexOf('/api/')>=0;}).map(function(e){return e.name;}).slice(-400))";
                string pr = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(probe)) ?? "[]";
                foreach (var n in JsonNode.Parse(pr)!.AsArray()) res.Add(n?.ToString());
            }
            catch { }
            try { core.Navigate("about:blank"); } catch { }
            return new JsonObject { ["status"] = 200, ["body"] = html, ["url"] = final, ["res"] = res };
        }
        finally
        {
            _renderGate.Release();
        }
    }

    internal async Task<JsonObject> TestRuleAsync(SiteRule rule)
    {
        var target = _tabs.FirstOrDefault(t => !t.IsLibrary && t.View.CoreWebView2 != null &&
            Uri.TryCreate(t.View.CoreWebView2.Source, UriKind.Absolute, out var u) &&
            (u.Host.ToLowerInvariant() == rule.Domain || u.Host.ToLowerInvariant().EndsWith("." + rule.Domain)));
        if (target == null)
            throw new BridgeError($"Abre primero una página de {rule.Domain} en otra pestaña de esta ventana y vuelve a probar.");

        string raw = await target.View.CoreWebView2.ExecuteScriptAsync(LibHost.TestScript(rule));
        var node = JsonNode.Parse(raw) as JsonObject ?? throw new BridgeError("No se pudo leer la página.");
        string title = node["title"]?.GetValue<string>() ?? "";
        string number = node["number"]?.GetValue<string>() ?? "";
        return new JsonObject
        {
            ["title"] = title, ["number"] = number, ["url"] = node["url"]?.GetValue<string>() ?? "",
            ["pageTitle"] = node["pageTitle"]?.GetValue<string>() ?? "", ["kind"] = rule.Kind,
            ["titleFound"] = title.Length > 0, ["numberFound"] = number.Length > 0
        };
    }

    private void OnLinkMessage(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var m = JsonSerializer.Deserialize<CredMsg>(e.WebMessageAsJson);
            if (m?.kind == "zb-dismiss-menu") { CloseActiveMenu(); CloseNativeDownloadFlyout(tab.View.CoreWebView2); return; }
            if (m?.kind == "zb-shortcut" && !string.IsNullOrEmpty(m.user))
            {
                BeginInvoke(new Action(() =>
                {
                    switch (m.user)
                    {
                        case "newtab": NewTab(null); break;
                        case "closetab": if (_current != null) CloseTab(_current); break;
                        case "reopen": ReopenClosedTab(); break;
                        case "private": new BrowserForm(true).Show(); break;
                        case "library": OpenLibrary(); break;
                        case "address": _addr.Focus(); _addr.SelectAll(); break;
                        case "find": ShowFind(); break;
                        case "findnext": FindStep(1); break;
                        case "findprev": FindStep(-1); break;
                        case "favorite": AddFavorite(); break;
                        case "history": ShowItems(Shared.History, "Historial", "history.json"); break;
                        case "downloads": DownloadCenter.ShowWindow(this); break;
                        case "print": PrintPage(); break;
                        case "reload": ReloadCurrent(); break;
                        case "pip": _ = TogglePip(); break;
                        case "back": GoBack(); break;
                        case "forward": GoForward(); break;
                    }
                }));
                return;
            }
            if (m?.kind != "zb-link" || string.IsNullOrEmpty(m.user)) return;
            tab.LastLinkUrl = m.user;
            tab.LastLinkTime = DateTime.UtcNow;
        }
        catch
        {
        }
    }

    /// <summary>
    /// Solo se abren nuevas pestañas cuando el usuario pulsa un enlace que apunta a esa dirección,
    /// cuando la ventana es del mismo sitio o cuando el sitio está permitido. Lo demás son
    /// ventanas emergentes (pop-ups / pop-unders publicitarios) y se bloquean.
    /// </summary>
    /// <summary>V88 · ¿Alguna regla $popup de las listas (uBlock Origin, EasyList...) bloquea esta ventana?</summary>
    private bool ListBlocksPopup(BrowserTab tab, string target)
    {
        try
        {
            var engine = Shared.Settings.ListEngine ? AdLists.Engine : null;
            if (engine == null || tab.IsLibrary) return false;
            if (!Uri.TryCreate(target, UriKind.Absolute, out var t) ||
                (t.Scheme != Uri.UriSchemeHttp && t.Scheme != Uri.UriSchemeHttps)) return false;
            string src = tab.View.CoreWebView2?.Source ?? "";
            if (!Uri.TryCreate(src, UriKind.Absolute, out var page)) return false;
            string pageHost = page.Host.ToLowerInvariant();
            if (IsShieldOff(pageHost)) return false;
            if (Shared.Settings.PopupAllowedSites.Contains(pageHost, StringComparer.OrdinalIgnoreCase)) return false;
            if ((FlagsFor(tab, src, pageHost) & PageFlags.AllowAll) != 0) return false;
            return engine.ShouldBlockPopup(t.AbsoluteUri, pageHost) != null;
        }
        catch
        {
            return false;
        }
    }

    private bool AllowPopup(BrowserTab tab, string target)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var t)) return false;
        if (Shield.IsTracker(t.Host)) return false;

        Uri.TryCreate(tab.View.CoreWebView2?.Source, UriKind.Absolute, out var page);
        string pageHost = page?.Host ?? "";

        if (pageHost.Length > 0 && Shared.Settings.PopupAllowedSites.Contains(pageHost, StringComparer.OrdinalIgnoreCase))
            return true;

        bool recentLink = DateTime.UtcNow - tab.LastLinkTime < TimeSpan.FromSeconds(3);
        if (recentLink)
        {
            Uri.TryCreate(tab.LastLinkUrl, UriKind.Absolute, out var l);
            if (l != null && (l.AbsoluteUri == t.AbsoluteUri || Shield.SameSite(l.Host, t.Host)))
            {
                tab.LastLinkTime = DateTime.MinValue;
                return true;
            }
        }

        return pageHost.Length > 0 && Shield.SameSite(pageHost, t.Host);
    }

    private void BlockPopup(BrowserTab tab, string target)
    {
        Shared.PopupsBlocked++;
        Shared.Blocked++;
        _pendingPopup = target;
        _pendingPopupSite = Uri.TryCreate(tab.View.CoreWebView2?.Source, UriKind.Absolute, out var p) ? p.Host : null;

        string host = Uri.TryCreate(target, UriKind.Absolute, out var u) ? u.Host : target;
        _lblLock.Text = $"EMERGENTE BLOQUEADA ({host}) · CLIC";
        _lblLock.ForeColor = Ui.Bad;
        _lblLock.Cursor = Cursors.Hand;
        _tips.SetToolTip(_lblLock, "Clic para abrirla igualmente o permitir ventanas de este sitio");
        _flashTimer.Stop();
        _flashTimer.Interval = 7000;
        _flashTimer.Start();
        UpdatePerf();
    }

    private void OpenPendingPopup()
    {
        string? url = _pendingPopup;
        string? site = _pendingPopupSite;
        if (url == null) return;

        _flashTimer.Stop();
        _flashTimer.Interval = 2200;
        _pendingPopup = null;
        _lblLock.Cursor = Cursors.Default;
        UpdateLock();

        var options = site != null
            ? new[] { "Cancelar", "Abrir una vez", "Permitir siempre en " + site }
            : new[] { "Cancelar", "Abrir una vez" };
        int r = Ask("Ventana emergente bloqueada",
            $"{site ?? "La página"} intentó abrir:\n{url}\n\n" +
            "Muchas páginas de anime, deportes o descargas abren anuncios, apuestas o sitios falsos así. " +
            "Ábrela solo si la esperabas.", options);

        if (r == 1) NewTab(url);
        else if (r == 2 && site != null)
        {
            if (!Shared.Settings.PopupAllowedSites.Contains(site, StringComparer.OrdinalIgnoreCase))
                Shared.Settings.PopupAllowedSites.Add(site);
            Store.Save("settings.json", Shared.Settings);
            NewTab(url);
        }
    }

    internal void Notify(string message) => Flash(message);
    internal void PersistSession() => SaveSession();
    internal int AskBig(string title, string text, params string[] options) => AskSized(title, text, Ui.S(720), Ui.S(440), options);

    private void Flash(string message)
    {
        _pendingPopup = null;
        _pendingDetect = null;
        _lblLock.Cursor = Cursors.Default;
        _flashTimer.Interval = 2200;
        _lblLock.Text = message.ToUpperInvariant();
        _lblLock.ForeColor = Ui.Accent;
        _flashTimer.Stop();
        _flashTimer.Start();
    }

    private void CopyUrl()
    {
        string? src = _current?.View.CoreWebView2?.Source;
        if (string.IsNullOrEmpty(src)) return;
        try
        {
            Clipboard.SetText(src);
            Flash("URL copiada");
        }
        catch
        {
            Flash("No se pudo copiar");
        }
    }

    private void AddFavorite()
    {
        var c = _current?.View.CoreWebView2;
        if (c == null) return;
        if (StartPage.IsStartPage(c.Source) || LibHost.IsLibraryUrl(c.Source))
        {
            Flash("Abre una página para añadirla");
            return;
        }
        if (Shared.Favorites.Any(x => x.Url == c.Source))
        {
            Flash("Ya está en favoritos");
            return;
        }
        Shared.Favorites.Insert(0, new Item
        {
            Title = string.IsNullOrWhiteSpace(c.DocumentTitle) ? c.Source : c.DocumentTitle,
            Url = c.Source
        });
        Store.Save("favorites.json", Shared.Favorites);
        RefreshAllQuick();
        Flash("Añadido a favoritos");
    }

    private void ShowFavorites()
    {
        ShowItems(Shared.Favorites, "Favoritos", "favorites.json");
        RefreshAllQuick();
    }

    private void ShowItems(List<Item> items, string title, string file)
    {
        using var f = Ui.DarkForm(title, Ui.S(900), Ui.S(560));
        var list = Ui.DarkList();

        void Fill()
        {
            list.Items.Clear();
            foreach (var x in items) list.Items.Add($"{x.Time:dd/MM HH:mm}   {x.Title}   ·   {x.Url}");
        }

        void OpenSelected()
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= items.Count) return;
            Navigate(items[list.SelectedIndex].Url);
            f.Close();
        }

        Fill();
        list.DoubleClick += (s, e) => OpenSelected();

        var row = Ui.ButtonRow();
        row.Controls.Add(Ui.DialogButton("Abrir", OpenSelected, primary: true));
        row.Controls.Add(Ui.DialogButton("Abrir en pestaña nueva", () =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= items.Count) return;
            NewTab(items[list.SelectedIndex].Url);
            f.Close();
        }));
        row.Controls.Add(Ui.DialogButton("Eliminar", () =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= items.Count) return;
            var removed = items[list.SelectedIndex];
            items.RemoveAt(list.SelectedIndex);
            Store.Save(file, items);
            if (file == "favorites.json")
            {
                if (SupabaseSync.IsSignedIn && !string.IsNullOrEmpty(removed.Url))
                    Program.Observe(SupabaseSync.DeleteFavoriteRemoteAsync(removed.Url), "Eliminar favorito en Supabase");
                RefreshAllQuick();
            }
            Fill();
        }));
        row.Controls.Add(Ui.DialogButton("Vaciar todo", () =>
        {
            if (Ask(title, "¿Eliminar todos los elementos?", "Eliminar todo", "Cancelar") != 0) return;
            items.Clear();
            Store.Save(file, items);
            Fill();
        }));

        f.Controls.Add(list);
        f.Controls.Add(Ui.DialogHeader($"{title} · {items.Count}"));
        f.Controls.Add(row);
        f.ShowDialog(this);
    }

    private async void ClearData()
    {
        if (Ask("Limpiar datos de navegación",
                "Se eliminarán cookies, caché, almacenamiento de sitios e historial.\n" +
                "Se cerrarán las sesiones abiertas. Las contraseñas de la bóveda NO se borran.",
                "Limpiar", "Cancelar") != 0)
            return;

        try
        {
            var c = _current?.View.CoreWebView2;
            if (c != null) await c.Profile.ClearBrowsingDataAsync();
            if (c != null)
            {
                Extras.ResetCerts();
                await c.ClearServerCertificateErrorActionsAsync();
            }
            if (!_isPrivate)
            {
                Shared.History.Clear();
                Store.Save("history.json", Shared.History);
                if (SupabaseSync.IsSignedIn)
                    Program.Observe(SupabaseSync.ClearHistoryRemoteAsync(), "Limpiar historial en Supabase");
            }
            Flash("Datos de navegación eliminados");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Info("No se pudieron limpiar los datos:\n\n" + ex.Message);
        }
    }

    // ═════════════════════════ Diálogos ═════════════════════════

    internal int Ask(string title, string text, params string[] options) =>
        AskSized(title, text, Ui.S(600), Ui.S(300), options);

    private int AskSized(string title, string text, int width, int height, params string[] options)
    {
        // V88 · El cuadro nunca es más grande que la pantalla y el texto largo se desplaza con barra.
        var wa = Screen.FromControl(this).WorkingArea;
        width = Math.Max(Ui.S(320), Math.Min(width, wa.Width - Ui.S(40)));
        height = Math.Max(Ui.S(200), Math.Min(height, wa.Height - Ui.S(40)));

        using var f = Ui.DarkForm(title, width, height);
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false;

        var body = new Label
        {
            Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
            AutoSize = true, MaximumSize = new Size(Math.Max(Ui.S(200), width - Ui.S(70)), 0),
            Location = Point.Empty, Padding = new Padding(Ui.S(18), Ui.S(14), Ui.S(18), Ui.S(14)),
            ForeColor = Ui.Fg, Font = Ui.Mono(10)
        };
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Ui.Bg };
        scroll.Controls.Add(body);
        Ui.DarkScroll(scroll);
        // La rueda del ratón desplaza el texto cuando el puntero está encima.
        scroll.MouseEnter += (s, e) => scroll.Focus();
        body.MouseEnter += (s, e) => scroll.Focus();

        f.KeyPreview = true;
        f.KeyDown += (s, e) =>
        {
            int y = -scroll.AutoScrollPosition.Y;
            int page = Math.Max(Ui.S(40), scroll.ClientSize.Height - Ui.S(30));
            int line = Ui.S(24);
            int? target = e.KeyCode switch
            {
                Keys.PageDown => y + page,
                Keys.PageUp => y - page,
                Keys.Down => y + line,
                Keys.Up => y - line,
                Keys.Home => 0,
                Keys.End => int.MaxValue / 2,
                _ => null
            };
            if (target is int v)
            {
                scroll.AutoScrollPosition = new Point(0, Math.Max(0, v));
                e.Handled = true;
            }
        };

        var row = Ui.ButtonRow(rightToLeft: true);

        int result = -1;
        for (int i = 0; i < options.Length; i++)
        {
            int index = i;
            row.Controls.Add(Ui.DialogButton(options[i], () =>
            {
                result = index;
                f.Close();
            }, primary: i == 0));
        }

        f.Controls.Add(scroll);
        f.Controls.Add(Ui.DialogHeader(title));
        f.Controls.Add(row);
        f.ShowDialog(Form.ActiveForm ?? this);
        return result;
    }


    private void ShowStabilityDiagnostic()
    {
        try
        {
            var proc = System.Diagnostics.Process.GetCurrentProcess();
            string runtime;
            try { runtime = CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { runtime = "No disponible"; }
            string report = $"ZHAITOS - DIAGNÓSTICO DE ESTABILIDAD\r\n" +
                $"Versión: {typeof(BrowserForm).Assembly.GetName().Version}\r\n" +
                $"Windows: {Environment.OSVersion}\r\n" +
                $"WebView2: {runtime}\r\n" +
                $"Memoria: {proc.WorkingSet64 / 1024 / 1024} MB\r\n" +
                $"Ventanas: {Shared.Windows.Count}\r\n" +
                $"Pestañas en esta ventana: {_tabs.Count}\r\n" +
                $"Suspendidas: {_tabs.Count(t => t.Suspended)}\r\n" +
                $"Descartadas: {_tabs.Count(t => t.Discarded)}\r\n" +
                $"Errores: {Path.Combine(Paths.Data, "errores.log")}\r\n" +
                $"Fecha: {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
            try { Clipboard.SetText(report); } catch (Exception ex) { Program.Log(ex); }
            Info(report + "\r\n\r\nEl informe fue copiado al portapapeles.", "Diagnóstico de estabilidad", Ui.S(720), Ui.S(560));
        }
        catch (Exception ex) { Program.Log(ex); Info("No se pudo generar el diagnóstico.\n\n" + ex.Message); }
    }
    private void Info(string text) => Ask("Zhaitos Browser", text, "Aceptar");


    private void Info(string text, string title, int width, int height) =>
        AskSized(title, text, width, height, "Cerrar");

    // ═════════════════════════ Cierre ═════════════════════════

    private void OnClosingWindow(object? sender, FormClosingEventArgs e)
    {
        // Última ventana normal con "limpiar al cerrar": se limpia primero y luego se cierra de verdad.
        if (!_exitClearDone && !_isPrivate && Shared.Settings.ClearOnExit &&
            e.CloseReason != CloseReason.WindowsShutDown && e.CloseReason != CloseReason.TaskManagerClosing &&
            !Shared.Windows.Any(w => w != this && !w._isPrivate) &&
            _current?.View.CoreWebView2 is { } exitCore)
        {
            _exitClearDone = true;
            e.Cancel = true;
            _ = ClearOnExitAsync(exitCore);
            return;
        }

        _dragTimerField?.Stop();
        _drag = null;
        _ghost?.Dispose();
        _ghost = null;
        _timer.Stop();
        _flashTimer.Stop();
        Shared.Windows.Remove(this);
        Shared.Vault.Locked -= OnVaultLocked;
        RefreshTrackingLevels();
        List<Item>? closingTabs = null;
        if (!_isPrivate && !Shared.Windows.Any(w => !w._isPrivate))
        {
            closingTabs = CollectRestorableTabs();
            SaveSession();
        }

        foreach (var t in _tabs)
        {
            try { t.Lifetime.Cancel(); t.Lifetime.Dispose(); } catch { }
            try { t.Lib?.Dispose(); } catch (Exception ex) { Program.Log(ex); }
            try { t.View.Dispose(); } catch (Exception ex) { Program.Log(ex); }
        }

        if (!_isPrivate && !Shared.Windows.Any(w => !w._isPrivate))
        {
            Store.Save("favorites.json", Shared.Favorites);
            Store.Save("history.json", Shared.History);
            Shared.Vault.Lock();
            if (SupabaseSync.IsSignedIn && closingTabs != null)
            {
                try { Task.Run(() => SupabaseSync.SyncAllAsync(closingTabs)).Wait(TimeSpan.FromSeconds(3)); }
                catch (Exception ex) { Program.Log(ex); }
            }
        }
    }
}
