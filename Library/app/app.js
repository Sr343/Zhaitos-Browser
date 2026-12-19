'use strict';
/* Zhaitos Biblioteca — interfaz. Fuentes: MangaDex, MyAnimeList (datos públicos vía Jikan) y archivos locales. */

/* ═══════════════ Puente con el programa ═══════════════ */
const Z = (() => {
  let seq = 0;
  const pending = new Map();
  const listeners = {};
  const wv = window.chrome && window.chrome.webview;
  if (wv) {
    wv.addEventListener('message', ev => {
      const d = ev.data;
      if (d && d.ev) {
        (listeners[d.ev] || []).forEach(f => { try { f(d); } catch (e) { console.error(e); } });
        return;
      }
      const p = d && pending.get(d.id);
      if (!p) return;
      pending.delete(d.id);
      if (d.ok) p.resolve(d.r); else p.reject(new Error(d.e || 'Error'));
    });
  }
  return {
    call(m, a = {}) {
      return new Promise((resolve, reject) => {
        if (!wv) { reject(new Error('Abre esta página desde Zhaitos Biblioteca')); return; }
        const id = ++seq;
        pending.set(id, { resolve, reject });
        wv.postMessage({ id, m, a });
      });
    },
    on(ev, f) { (listeners[ev] = listeners[ev] || []).push(f); }
  };
})();

/* ═══════════════ Utilidades ═══════════════ */
const $ = (s, r = document) => r.querySelector(s);
const sleep = ms => new Promise(r => setTimeout(r, ms));

/* V71 · append(null) del DOM escribe el texto "null" (aparecía arriba de la ficha de anime).
   Se filtran null/undefined/false en append/prepend de toda la Biblioteca. */
(() => {
  for (const proto of [Element.prototype, DocumentFragment.prototype]) {
    for (const name of ['append', 'prepend']) {
      const orig = proto[name];
      proto[name] = function (...nodes) { return orig.apply(this, nodes.filter(n => n != null && n !== false)); };
    }
  }
})();

function h(tag, props, ...kids) {
  const el = document.createElement(tag);
  if (props) {
    for (const [k, v] of Object.entries(props)) {
      if (v == null || v === false) continue;
      if (k === 'class') el.className = v;
      else if (k === 'text') el.textContent = v;
      else if (k === 'style') el.style.cssText = v;
      else if (k === 'value') el.value = v;
      else if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), v);
      else el.setAttribute(k, v === true ? '' : v);
    }
  }
  for (const c of kids.flat(Infinity)) {
    if (c == null || c === false) continue;
    el.append(c instanceof Node ? c : String(c));
  }
  return el;
}

function btn(label, fn, cls) {
  return h('button', { class: 'btn' + (cls ? ' ' + cls : ''), text: label, onclick: ev => { ev.stopPropagation(); fn(ev); } });
}

function select(options, value) {
  const s = h('select');
  for (const [v, label] of options) s.append(h('option', { value: v, text: label }));
  s.value = value;
  return s;
}

const media = {
  img: u => 'https://media.zhaid/img?u=' + encodeURIComponent(u),
  page: (t, n) => `https://media.zhaid/page?t=${t}&n=${n}`,
  file: t => 'https://media.zhaid/file?t=' + t,
  sub: t => 'https://media.zhaid/sub?t=' + t,
  dl: (m, c, n) => `https://media.zhaid/dl?m=${m}&c=${c}&n=${n}`,
  srv: (id, target) => 'https://media.zhaid/srv?s=' + encodeURIComponent(id) + '&u=' + encodeURIComponent(target)
};

function initials(s) {
  return (s || '?').replace(/[^\p{L}\p{N} ]/gu, ' ').split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0]).join('').toUpperCase() || '?';
}

function stripHtml(s) {
  return (s || '').replace(/<br\s*\/?>/gi, '\n').replace(/<[^>]+>/g, '')
    .replace(/&quot;/g, '"').replace(/&#0?39;/g, "'").replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&amp;/g, '&')
    .replace(/\n{3,}/g, '\n\n').trim();
}

function stripMarkdown(s) {
  return (s || '').replace(/\[([^\]]+)\]\([^)]+\)/g, '$1').replace(/\*\*|__/g, '').replace(/^-{3,}$/gm, '').replace(/\n{3,}/g, '\n\n').trim();
}

function timeLeft(sec) {
  if (sec <= 0) return 'ya disponible';
  const d = Math.floor(sec / 86400), hh = Math.floor(sec % 86400 / 3600), m = Math.floor(sec % 3600 / 60);
  return d ? `${d}d ${hh}h` : hh ? `${hh}h ${m}m` : `${m}m`;
}

function fmtWhen(ts) {
  return new Date(ts * 1000).toLocaleString('es', { weekday: 'long', day: 'numeric', month: 'long', hour: '2-digit', minute: '2-digit' });
}

function toast(msg, ms = 2800) {
  const t = h('div', { class: 'toast', text: msg });
  $('#toasts').append(t);
  setTimeout(() => t.classList.add('out'), ms);
  setTimeout(() => t.remove(), ms + 400);
}

function loading(text = 'CARGANDO...') { return h('div', { class: 'loading', text }); }

function errorBox(err, retry) {
  return h('div', { class: 'err' }, h('span', { text: '⚠ ' + (err && err.message ? err.message : String(err)) }), retry ? btn('REINTENTAR', retry) : null);
}

function empty(msg, ...actions) {
  return h('div', { class: 'empty' }, h('div', { text: msg }), actions.length ? h('div', { class: 'row' }, actions) : null);
}

function card({ cover, title, sub, badge, mark, onclick }) {
  const cv = h('div', { class: 'cv' });
  const fallback = () => { cv.querySelector('img')?.remove(); cv.prepend(h('div', { class: 'nocv', text: initials(title) })); };
  if (cover) {
    const im = h('img', { src: cover, loading: 'lazy', alt: '' });
    im.addEventListener('error', fallback, { once: true });
    cv.append(im);
  } else {
    cv.append(h('div', { class: 'nocv', text: initials(title) }));
  }
  if (badge) cv.append(h('span', { class: 'badge', text: badge }));
  if (mark) cv.append(h('span', { class: 'badge mark', text: mark }));
  return h('div', { class: 'card', title, onclick }, cv, h('div', { class: 'ct', text: title }), sub ? h('div', { class: 'cs', text: sub }) : null);
}

/* ═══════════════ Mis sitios (proveedores añadidos por ti) ═══════════════ */
function validSiteUrl(u) {
  try {
    const x = new URL(u.replace('{q}', 'x'));
    return x.protocol === 'https:' || x.protocol === 'http:';
  } catch { return false; }
}

function siteLink(site, title) {
  return site.url.includes('{q}') ? site.url.split('{q}').join(encodeURIComponent(title || '')) : site.url;
}

/** Dirección de entrada de un sitio: la guardada, o la página principal si es una búsqueda con {q}. */
function siteHome(site) {
  if (!site.url.includes('{q}')) return site.url;
  try {
    const o = new URL(site.url.split('{q}').join('')).origin;
    return o && o !== 'null' ? o + '/' : site.url;
  } catch { return site.url; }
}

/** Barra fija con un botón por cada sitio que añadiste. Se abre en esta misma pestaña; Atrás vuelve aquí. */
function renderSitesBar() {
  const bar = $('#sites');
  if (!bar) return;
  bar.textContent = '';
  const allSites = (S.settings && Array.isArray(S.settings.sites)) ? S.settings.sites : [];
  const category = ['manga','anime','donghua'].includes(R && R.tab) ? R.tab : null;
  const sites = category ? allSites.filter(st => Array.isArray(st.types) && st.types.includes(category)) : allSites;
  bar.append(h('span', { class: 'lbl', text: category ? 'MIS SITIOS · ' + category.toUpperCase() : 'MIS SITIOS' }));
  if (!sites.length) {
    bar.append(h('span', { class: 'none', text: category ? 'No hay sitios configurados para esta categoría.' : 'Aún no añadiste ninguno.' }));
  } else {
    for (const st of sites) {
      const target = siteHome(st);
      bar.append(h('button', { class: 'site', type: 'button', text: st.name, title: target, onclick: () => openSame(target) }));
    }
  }
  bar.append(h('button', { class: 'add', type: 'button', text: sites.length ? '+' : '+ AÑADIR', title: 'Añadir o quitar sitios (AJUSTES → MIS SITIOS)', onclick: () => go('settings') }));
}

/** Botones para abrir la serie en tus sitios y en tu enlace guardado. */
function mySitesBox(kind, title, getEntry, ensureEntry) {
  const box = h('div', { class: 'dside' });
  const paint = () => {
    box.textContent = '';
    const sites = S.settings.sites.filter(x => Array.isArray(x.types) && x.types.includes(kind));
    const e = getEntry();
    if (sites.length || (e && (e.myUrl || e.lastUrl))) box.append(h('div', { class: 'dim', text: 'MIS SITIOS' }));
    if (e && e.myUrl) box.append(btn('★ MI ENLACE ↗', () => openSame(e.myUrl), 'primary'));
    if (e && e.lastUrl && e.lastUrl !== e.myUrl) box.append(btn('↻ ÚLTIMA PÁGINA VISITADA ↗', () => openSame(e.lastUrl)));
    for (const st of sites) box.append(btn((st.url.includes('{q}') ? 'BUSCAR EN ' : 'ABRIR ') + st.name.toUpperCase() + ' ↗', () => openSame(siteLink(st, title))));
    box.append(btn(e && e.myUrl ? 'CAMBIAR MI ENLACE' : '+ GUARDAR MI ENLACE', () => {
      const cur = (getEntry() && getEntry().myUrl) || '';
      const u = prompt('Pega la dirección de esta serie en tu sitio (vacío para quitarla):', cur);
      if (u === null) return;
      const v = u.trim();
      if (v && !validSiteUrl(v)) { toast('Dirección no válida: debe empezar por http:// o https://'); return; }
      const ent = ensureEntry();
      if (v) ent.myUrl = v; else delete ent.myUrl;
      save();
      paint();
    }));
    if (!sites.length) box.append(h('div', { class: 'dim', style: 'font-size:11px', text: 'Añade tus sitios en AJUSTES → MIS SITIOS.' }));
  };
  paint();
  return box;
}

function openUrl(url) { Z.call('open.url', { url }).catch(e => toast(e.message)); }

/** Abre uno de TUS sitios en esta misma pestaña. Con Atrás (Alt+←) la Biblioteca vuelve a donde estabas. */
function openSame(url) {
  try { sessionStorage.setItem('zb.back', JSON.stringify({ R, d: LASTD })); } catch (e) {}
  Z.call('open.url', { url, same: true }).catch(e => toast(e.message));
}

/** Si se llega aquí con Atrás/Adelante, devuelve el lugar guardado al salir (o null). */
function takeBack() {
  try {
    const nav = performance.getEntriesByType('navigation')[0];
    if (!nav || nav.type !== 'back_forward') return null;
    const b = JSON.parse(sessionStorage.getItem('zb.back') || 'null');
    if (!b || typeof b !== 'object' || !b.R) return null;
    const tab = b.R.tab, sub = b.R.sub;
    if (!TABS.some(x => x[0] === tab)) return null;
    if (SUBS[tab] && !SUBS[tab].some(x => x[0] === sub)) return null;
    return { R: { tab, sub: SUBS[tab] ? sub : 'lib' }, d: b.d && typeof b.d === 'object' ? b.d : null };
  } catch (e) { return null; }
}

function reopenDetail(d) {
  try {
    if (d.t === 'md' && typeof d.id === 'string') openMangaDex(d.id);
    else if (d.t === 'local' && typeof d.key === 'string') openLocalManga(d.key);
    else if (d.t === 'anime' && Number.isFinite(d.id)) openAnime(d.id);
    else if (d.t === 'video' && typeof d.key === 'string') openVideoSeries(d.key);
  } catch (e) {}
}

/* ═══════════════ Estado y guardado ═══════════════ */
const DEFAULT = {
  v: 1,
  settings: { langs: ['es-la', 'es'], dataSaver: false, mode: 'paged', dir: 'rtl', fit: 'height', autoNext: true, hideExternal: true, oneVersion: true, sites: [{"id":"zdef01","name":"Lectovela","url":"https://leer.lectovela.com/","types":["manga"]},{"id":"zdef02","name":"VerManhwa","url":"https://vermanhwa.com/","types":["manga"]},{"id":"zdef03","name":"ManhwaWeb","url":"https://manhwaweb.com/","types":["manga"]},{"id":"zdef04","name":"ZonaTMO","url":"https://zonatmo.net/","types":["manga"]},{"id":"znew02","name":"MHScans","url":"https://mhscans.com/","types":["manga"]},{"id":"znew03","name":"LeerCapitulo","url":"https://www.leercapitulo.co/","types":["manga"]},{"id":"zdef06","name":"OlympusXYZ","url":"https://olympusxyz.com/","types":["manga"]},{"id":"zdef12","name":"Crunchyroll","url":"https://www.crunchyroll.com/","types":["anime"]},{"id":"zdef07","name":"TioAnime","url":"https://tioanime.com/","types":["anime"]},{"id":"zdef08","name":"JKAnime","url":"https://jkanime.net/","types":["anime"]},{"id":"zdef09","name":"AnimeFLV","url":"https://animeflv.or.at/","types":["anime"]},{"id":"zdef10","name":"TioDonghua","url":"https://tiodonghua.lat/","types":["donghua"]},{"id":"zdef11","name":"MundoDonghua","url":"https://www.mundodonghua.com/","types":["donghua"]}] },
  manga: {},
  anime: {},
  videos: {},
  detected: []
};
let S = structuredClone(DEFAULT);
let saveTimer = 0;

function save() {
  clearTimeout(saveTimer);
  saveTimer = setTimeout(() => {
    Z.call('store.save', { data: JSON.stringify(S) }).catch(e => toast('No se pudo guardar: ' + e.message));
  }, 700);
}


/* V70 · Sitios predeterminados garantizados.
   Cualquier sitio predeterminado que falte se añade, salvo que el usuario lo haya quitado a propósito.
   Así funciona igual en instalaciones nuevas, en datos migrados de la antigua Zhaitos Biblioteca y en
   instalaciones que conservaron datos de versiones viejas. */
const RETIRED_SITES = ['zdef05', 'znew01'];   // Visual Ikigai, MundoManhwa
function syncDefaultSites() {
  const st = S.settings;
  if (!Array.isArray(st.sites)) st.sites = [];
  if (!Array.isArray(st.removedDefaults)) st.removedDefaults = [];
  st.sites = st.sites.filter(x => x && typeof x === 'object' && x.url && !RETIRED_SITES.includes(x.id));
  for (const x of st.sites) if (!Array.isArray(x.types) || !x.types.length) x.types = ['manga'];
  let added = 0;
  for (const d of DEFAULT.settings.sites) {
    if (st.removedDefaults.includes(d.id)) continue;
    const host = (() => { try { return new URL(d.url).hostname.replace(/^www\./, ''); } catch { return ''; } })();
    const exists = st.sites.some(x => x.id === d.id || (host && (() => { try { return new URL(x.url).hostname.replace(/^www\./, '') === host; } catch { return false; } })()));
    if (!exists) { st.sites.push(structuredClone(d)); added++; }
  }
  return added;
}
function restoreDefaultSites() {
  S.settings.removedDefaults = [];
  const n = syncDefaultSites();
  save();
  return n;
}

async function loadState() {
  try {
    const text = await Z.call('store.load');
    if (!text) { syncDefaultSites(); return; }
    const o = JSON.parse(text);
    S = Object.assign(structuredClone(DEFAULT), o);
    S.settings = Object.assign({}, DEFAULT.settings, o.settings || {});
    if (!Array.isArray(S.settings.langs) || !S.settings.langs.length) S.settings.langs = DEFAULT.settings.langs.slice();
    syncDefaultSites();
  } catch (e) {
    toast('No se pudo leer la biblioteca: ' + e.message, 5000);
  }
}

/* ═══════════════ V47 · Conectores web integrados (estático + renderizado) ═══════════════ */
const MADARA = (base) => [q => base + '?s=' + encodeURIComponent(q) + '&post_type=wp-manga', q => base + '?s=' + encodeURIComponent(q)];
const WEB_SOURCES = {
  zdef01: { name: 'Lectovela', home: 'https://leer.lectovela.com/', render: true, catalog: ['https://leer.lectovela.com/manga/', 'https://leer.lectovela.com/'], search: [q => 'https://leer.lectovela.com/?s=' + encodeURIComponent(q) + '&post_type=wp-manga', q => 'https://leer.lectovela.com/?s=' + encodeURIComponent(q), q => 'https://leer.lectovela.com/manga/?s=' + encodeURIComponent(q)] },
  zdef02: { name: 'VerManhwa', home: 'https://vermanhwa.com/', render: true, catalog: ['https://vermanhwa.com/manga/', 'https://vermanhwa.com/'], search: [q => 'https://vermanhwa.com/?s=' + encodeURIComponent(q) + '&post_type=wp-manga', q => 'https://vermanhwa.com/?s=' + encodeURIComponent(q), q => 'https://vermanhwa.com/manga/?s=' + encodeURIComponent(q)] },
  zdef03: { name: 'ManhwaWeb', home: 'https://manhwaweb.com/', render: true, catalog: ['https://manhwaweb.com/library', 'https://manhwaweb.com/'], search: [q => 'https://manhwaweb.com/library?buscar=' + encodeURIComponent(q), ...MADARA('https://manhwaweb.com/')] },
  zdef04: { name: 'ZonaTMO', home: 'https://zonatmo.net/', catalog: ['https://zonatmo.net/library', 'https://zonatmo.net/'], search: [q => 'https://zonatmo.net/library?_pg=1&title=' + encodeURIComponent(q), q => 'https://zonatmo.net/library?title=' + encodeURIComponent(q), ...MADARA('https://zonatmo.net/')] },
  zdef06: { name: 'OlympusXYZ', home: 'https://olympusxyz.com/', api: 'olympus', render: true, catalog: ['https://olympusxyz.com/series', 'https://olympusxyz.com/'], search: [q => 'https://olympusxyz.com/series?search=' + encodeURIComponent(q), q => 'https://olympusxyz.com/series?name=' + encodeURIComponent(q), ...MADARA('https://olympusxyz.com/')] },
  znew02: { name: 'MHScans', home: 'https://mhscans.com/', render: true, catalog: ['https://mhscans.com/library','https://mhscans.com/'], search: [q=>'https://mhscans.com/search?q='+encodeURIComponent(q), ...MADARA('https://mhscans.com/')] },
  znew03: { name: 'LeerCapitulo', home: 'https://www.leercapitulo.co/', render: true, catalog: ['https://www.leercapitulo.co/manga/'], search: [q=>'https://www.leercapitulo.co/manga/?s='+encodeURIComponent(q), ...MADARA('https://www.leercapitulo.co/')] }
};
const WORK_RX = /\/(manga|mangas|manhwa|manhua|series|serie|comic|comics|obra|obras|library\/manga|library\/manhwa|library\/manhua|webtoon|titulo|title)\/[^\/?#]+/i;
const CHAP_RX = /(chapter|capitulo|capítulo|cap-|\/cap\/|\/c\/|episodio|viewer|leer\/|\/read\/|\/ch-|\/ch\/|\/reader\/)/i;
const BAD_IMG = /(logo|avatar|icon|favicon|banner|sprite|placeholder|loading|emoji|discord|patreon|kofi|ko-fi|paypal|ads?[\/_-]|gravatar|\.svg)/i;

function wimg(u, site) { return u ? 'https://media.zhaid/wimg?u=' + encodeURIComponent(u) + '&r=' + encodeURIComponent(site) : ''; }
function absUrl(u, b) { try { return new URL(u, b).href; } catch { return ''; } }
function firstText(el, ss) { for (const s of ss) { const n = el.querySelector(s); if (n && n.textContent.trim()) return n.textContent.trim().replace(/\s+/g, ' '); } return ''; }
function imgSrc(n) {
  const cand = n.getAttribute('data-src') || n.getAttribute('data-lazy-src') || n.getAttribute('data-original') || n.getAttribute('data-url') ||
    (n.getAttribute('data-srcset') || n.getAttribute('srcset') || '').split(',').map(x => x.trim().split(' ')[0]).filter(Boolean).pop() || n.getAttribute('src') || '';
  return cand.trim();
}
function bgSrc(n) {
  const attr = n.getAttribute('data-setbg') || n.getAttribute('data-bg') || '';
  if (attr && attr.trim()) return attr.trim();
  const st = (n.getAttribute('style') || '').replace(/&quot;/gi, '"').replace(/&#39;/g, "'");
  const m = /url\((['"]?)([^'")]+)\1\)/.exec(st);
  return m ? m[2].trim() : '';
}
function coverIn(el, base) {
  for (const n of el.querySelectorAll('img')) { const u = imgSrc(n); if (u && !u.startsWith('data:') && !BAD_IMG.test(u)) return absUrl(u, base); }
  for (const n of [el, ...el.querySelectorAll('[data-setbg],[data-bg],[style*="url("]')]) { const u = bgSrc(n); if (u && !BAD_IMG.test(u)) return absUrl(u, base); }
  return '';
}
function cleanTitle(t) { return (t || '').replace(/\s+/g, ' ').replace(/^(leer|ver)\s+/i, '').trim(); }

async function webDoc(url, source, opts = {}) {
  const x = WEB_SOURCES[source];
  const useRender = opts.render ?? x.render;
  let r;
  if (!useRender) {
    try { r = await Z.call('web.get', { url }); } catch (e) { r = null; }
    if (r && r.status >= 200 && r.status < 400 && r.body && !/cf-chl|challenge-platform|Just a moment/i.test(r.body)) {
      return { doc: new DOMParser().parseFromString(r.body, 'text/html'), url: r.url || url, rendered: false };
    }
  }
  r = await Z.call('web.render', { url, wait: opts.wait || 10000 });
  if (!r || !r.body) throw new Error('La fuente no respondió.');
  return { doc: new DOMParser().parseFromString(r.body, 'text/html'), url: r.url || url, rendered: true };
}

function parseWebCards(doc, base, source) {
  const host = new URL(WEB_SOURCES[source].home).hostname.replace(/^www\./, '');
  const seen = new Map();
  for (const a of doc.querySelectorAll('a[href]')) {
    const url = absUrl(a.getAttribute('href'), base);
    if (!url) continue;
    let u; try { u = new URL(url); } catch { continue; }
    if (!u.hostname.replace(/^www\./, '').endsWith(host)) continue;
    if (!WORK_RX.test(u.pathname) || CHAP_RX.test(u.pathname)) continue;
    const key = u.origin + u.pathname.replace(/\/+$/, '');
    // contenedor: sube hasta encontrar portada
    let box = a, cover = coverIn(a, base);
    for (let i = 0; i < 4 && !cover && box.parentElement; i++) { box = box.parentElement; if (box.querySelectorAll('a[href]').length > 12) break; cover = coverIn(box, base); }
    const title = cleanTitle(a.getAttribute('title') || firstText(box, ['h3', 'h4', 'h2', '.post-title', '.manga-title', '.tt', '.title', '[class*="title"]', '[class*="name"]']) ||
      (a.querySelector('img') && a.querySelector('img').getAttribute('alt')) || a.textContent);
    const prev = seen.get(key);
    if (prev) { if (!prev.cover && cover) prev.cover = cover; if ((!prev.title || prev.title.length < 2) && title) prev.title = title; continue; }
    if (/\/(novela|novelas|novel|novels)\//i.test(u.pathname) || /\b(novela|novel|light novel)\b/i.test(title)) continue;
    if (!title || title.length > 160) { seen.set(key, { url: key + '/', title: '', cover }); continue; }
    seen.set(key, { url: key + '/', title, cover });
  }
  return [...seen.values()].filter(x => x.title && x.title.length > 1).slice(0, 80)
    .map(x => ({ src: 'web', provider: source, url: x.url, title: x.title, rawCover: x.cover, cover: wimg(x.cover, WEB_SOURCES[source].home), sub: WEB_SOURCES[source].name }));
}

function normTxt(t) { return (t || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/[^a-z0-9 ]+/g, ' ').replace(/\s+/g, ' ').trim(); }
function matchesQuery(title, q) {
  const words = normTxt(q).split(' ').filter(w => w.length > 2 && !['del', 'las', 'los', 'una', 'que', 'the'].includes(w));
  if (!words.length) return true;
  const t = normTxt(title);
  const hit = words.filter(w => t.includes(w)).length;
  const compact = t.replace(/ /g, '');
  const qCompact = normTxt(q).replace(/ /g, '');
  return compact.includes(qCompact) || hit >= 1;
}

/* ── Olympus: API JSON pública del sitio (más fiable que leer el HTML) ── */
const OLY = { site: 'https://olympusxyz.com', panel: 'https://panel.olympusxyz.com' };
function netMsg(e) {
  const m = String((e && e.message) || e || '');
  if (/host desconocido|no such host|nombre.*host|resolve/i.test(m)) return 'No se pudo encontrar el servidor de la fuente (DNS).';
  if (/timed? ?out|tiempo/i.test(m)) return 'La fuente tardó demasiado en responder.';
  return m;
}
async function webJson(url, page) {
  let first = null;
  try {
    const r = await Z.call('web.get', { url });
    if (r && r.status >= 200 && r.status < 400) { try { return JSON.parse(r.body); } catch { first = new Error('respuesta no válida'); } }
    else first = new Error('HTTP ' + (r && r.status));
  } catch (e) { first = e; }
  // Plan B: la petición se hace desde una página real del sitio (DNS, cookies y anti-bot del navegador)
  try {
    const r = await Z.call('web.fetch', { url, page: page || url });
    if (r && r.status >= 200 && r.status < 400) return JSON.parse(r.body);
    throw new Error('La fuente respondió ' + (r && r.status));
  } catch (e2) { throw new Error(netMsg(first) + ' · ' + netMsg(e2)); }
}
async function olyJson(url) { return webJson(url, OLY.site + '/'); }
function olyArr(j) { if (Array.isArray(j)) return j; if (!j || typeof j !== 'object') return []; for (const k of ['data', 'series', 'items', 'results']) { const v = j[k]; if (Array.isArray(v)) return v; if (v && typeof v === 'object') { const w = olyArr(v); if (w.length) return w; } } return []; }
function olyFind(o, key, depth = 0) { if (!o || typeof o !== 'object' || depth > 5) return null; if (Array.isArray(o[key])) return o[key]; for (const v of Object.values(o)) { const r = olyFind(v, key, depth + 1); if (r) return r; } return null; }
function olyName(x) { return cleanTitle(x.name || x.title || x.nombre || ''); }
function olyCover(x) { const c = x.cover || x.thumbnail || x.image || x.portada || (x.media && x.media.cover) || ''; return typeof c === 'string' ? absUrl(c, OLY.site) : (c && (c.url || c.src)) ? absUrl(c.url || c.src, OLY.site) : ''; }
function olyIsNovel(x) { return /novel/i.test(String(x.type || x.tipo || '')); }
let OLY_LIST = null, OLY_AT = 0;
async function olySearch(q) {
  if (!OLY_LIST || Date.now() - OLY_AT > 10 * 60 * 1000) { OLY_LIST = olyArr(await olyJson(OLY.site + '/api/series/list')); OLY_AT = Date.now(); }
  let rows = OLY_LIST.filter(x => x && x.slug && olyName(x) && !olyIsNovel(x));
  if (q) {
    const nq = normTxt(q);
    rows = rows.filter(x => normTxt(olyName(x)).includes(nq) || matchesQuery(olyName(x), q));
    rows.sort((a, b) => (normTxt(olyName(b)).includes(nq) ? 1 : 0) - (normTxt(olyName(a)).includes(nq) ? 1 : 0));
  }
  return rows.slice(0, 80).map(x => {
    const raw = olyCover(x);
    return { src: 'web', provider: 'zdef06', slug: x.slug, url: OLY.site + '/series/comic-' + x.slug, title: olyName(x), rawCover: raw, cover: wimg(raw, OLY.site + '/'), sub: 'OlympusXYZ' };
  });
}
const OLY_BACKENDS = ['https://panel.olympusxyz.com', 'https://olympusxyz.com', 'https://dashboard.olympusxyz.com'];
let OLY_BACK = null;
async function olyChapters(slug) {
  const order = OLY_BACK ? [OLY_BACK, ...OLY_BACKENDS.filter(x => x !== OLY_BACK)] : OLY_BACKENDS;
  let lastErr = null;
  for (const base of order) {
    try {
      const out = [], seen = new Set();
      for (let page = 1; page <= 200; page++) {
        const j = await olyJson(base + '/api/series/' + slug + '/chapters?page=' + page + '&direction=asc&type=comic');
        const arr = olyArr(j);
        let added = 0;
        for (const c of arr) {
          if (!c || c.id == null || seen.has(c.id)) continue;
          seen.add(c.id); added++;
          const num = String(c.name ?? c.number ?? c.chapter ?? '').replace(/^(cap[ií]tulo|chapter)\s*/i, '').trim();
          out.push({ id: 'olympus:' + slug + ':' + c.id, num, title: (c.title && c.title !== c.name) ? cleanTitle(c.title) : '', chapter: num, web: true, provider: 'zdef06' });
        }
        const meta = j.meta || (j.data && !Array.isArray(j.data) && j.data.meta) || {};
        const last = +(meta.last_page || meta.lastPage || j.last_page || 0);
        if (!arr.length || !added || (last && page >= last)) break;
      }
      if (out.length) { OLY_BACK = base; return out; }
    } catch (err) { lastErr = err; }
  }
  if (lastErr) throw lastErr;
  return [];
}
async function olyOpen(e, body) {
  let slug = e.slug;
  if (!slug) { const m = /\/series\/(?:comic-)?([^\/?#]+)/.exec(e.url); slug = m && m[1]; }
  // el slug cambia con el tiempo: si falla, se refresca desde el catálogo
  let det;
  try { det = await olyJson(OLY.site + '/api/series/' + slug + '?type=comic'); }
  catch (err) {
    OLY_LIST = null;
    const hit = (await olySearch(e.title)).find(x => normTxt(x.title) === normTxt(e.title));
    if (!hit) throw err;
    slug = hit.slug; det = await olyJson(OLY.site + '/api/series/' + slug + '?type=comic');
  }
  const d = (det && det.data) || det || {};
  const chapters = await olyChapters(slug);
  const raw = olyCover(d) || e.rawCover;
  const tags = (d.genres || d.generos || []).map(g => typeof g === 'string' ? g : (g.name || g.nombre)).filter(Boolean);
  const status = d.status && (d.status.name || d.status);
  body.textContent = '';
  if (!chapters.length) { body.append(empty('Olympus no devolvió capítulos para esta obra.')); return; }
  renderMangaDetail(body, { key: 'web:olympus:' + (d.id || slug), src: 'web', title: olyName(d) || e.title, cover: raw ? wimg(raw, OLY.site + '/') : e.cover, url: e.url, provider: 'zdef06' },
    { desc: cleanTitle(d.summary || d.description || d.sinopsis || ''), tags, info: ['OlympusXYZ', typeof status === 'string' ? status : ''].filter(Boolean), link: e.url }, chapters);
}
async function olyPages(c) {
  let [, slug, id] = c.id.split(':');
  const api = async sl => {
    const j=await olyJson(OLY.site+'/api/capitulo/'+sl+'/'+id+'?type=comic');
    const pages=olyFind(j,'pages')||[];
    return pages.map(p=>typeof p==='string'?p:(p.url||p.src||p.image||'')).filter(Boolean);
  };
  let urls=[];
  try{urls=await api(slug)}catch{}
  // Slugs de Olympus caducan. Refrescar catálogo y localizar la serie por el slug base/id antes de rendirse.
  if(!urls.length){
    try{
      OLY_LIST=olyArr(await olyJson(OLY.site+'/api/series/list?ts='+Date.now()));OLY_AT=Date.now();
      const base=slug.replace(/-\d{8,}-\d+$/,'');
      const hit=OLY_LIST.find(x=>x&&x.slug&&(x.slug===slug||x.slug.startsWith(base)));
      if(hit&&hit.slug){slug=hit.slug;urls=await api(slug);}
    }catch{}
  }
  if(urls.length)return urls.map(u=>wimg(absUrl(u,OLY.site),OLY.site+'/'));
  // Respaldo oficial visible: /capitulo/{chapterId}/comic-{slug}
  const publicUrl=OLY.site+'/capitulo/'+id+'/comic-'+slug;
  const r=await webDoc(publicUrl,'zdef06',{render:true,wait:18000});
  return chapterImgs(r.doc,r.url,'zdef06').map(u=>wimg(u,OLY.site+'/'));
}

async function webSearch(source, q) {
  const x = WEB_SOURCES[source];
  if (x.api === 'olympus') return olySearch(q);

  const urls = q ? x.search.map(f => f(q)) : x.catalog;
  let lastErr = null, fallback = [];
  for (const url of urls) {
    for (const render of (x.render ? [true] : [false, true])) {
      try {
        const r = await webDoc(url, source, { render });
        let rows = parseWebCards(r.doc, r.url, source);
        if (q) { const f = rows.filter(e => matchesQuery(e.title, q)); if (!f.length && rows.length && !fallback.length) fallback = []; rows = f; }
        if (rows.length) return rows;
      } catch (e) { lastErr = e; }
    }
  }
  if (lastErr && !fallback.length) throw lastErr;
  return fallback;
}

const CTA_RX = /^(empezar|comenzar|iniciar|continuar|seguir)?\s*(a\s+)?(leer|ver)(\s+(ahora|primero|ya|el\s+primero|el\s+último|el\s+ultimo|desde\s+el\s+inicio))?$|primer\s+cap|[uú]ltimo\s+cap|^start\s+reading|^read\s+(first|last|now)/i;
function parseChapters(doc, base, source, workUrl) {
  const host = new URL(WEB_SOURCES[source].home).hostname.replace(/^www\./, '');
  const work = new URL(workUrl).pathname.replace(/\/+$/, '');
  const collect = list => {
    const out = [], seen = new Set();
    for (const a of list) {
      const url = absUrl(a.getAttribute('href'), base);
      if (!url || seen.has(url)) continue;
      let u; try { u = new URL(url); } catch { continue; }
      if (!u.hostname.replace(/^www\./, '').endsWith(host)) continue;
      const p = u.pathname.replace(/\/+$/, '');
      if (p === work || !(CHAP_RX.test(p) || (p.startsWith(work + '/') && /\d/.test(p.slice(work.length))))) continue;
      if (a.closest(NOT_READER)) continue;
      let t = cleanTitle(firstText(a, ['.chapternum', '.chapter-title', '[class*="title"]', 'span']) || a.textContent);
      const cta = !t || CTA_RX.test(t);
      if (t.length > 120) t = t.slice(0, 120);
      const num = (/(?:cap[ií]tulo|chapter|cap\.?|ch\.?|episodio)\s*#?\s*(\d+(?:\.\d+)?)/i.exec(t) || /(?:^|\D)(\d+(?:\.\d+)?)(?:\D|$)/.exec(cta ? '' : t) || /(?:cap[ií]tulo|chapter|cap|ch|c)[-_\/]?(\d+(?:\.\d+)?)\/?$/i.exec(p) || /(\d+(?:\.\d+)?)\/?$/.exec(p) || [])[1] || '';
      const numOk = num && num.replace('.', '').length <= 5 ? num : '';
      seen.add(url);
      out.push({ id: url, num: numOk, title: cta ? '' : (t.replace(/^(cap[ií]tulo|chapter|cap\.?)\s*#?\s*\d+(\.\d+)?\s*[-:·]?\s*/i, '') || ''), chapter: numOk, web: true, provider: source, cta });
    }
    return out;
  };
  const pref = doc.querySelectorAll('.wp-manga-chapter a, .chapter-link, .chapter-list a, .chapters a, #chapterlist a, .eplister a, [class*="chapter"] a, [class*="capitulo"] a, a[class*="chapter"]');
  let out = pref.length ? collect(pref) : [];
  if (!out.filter(c => !c.cta).length) out = collect(doc.querySelectorAll('a[href]'));
  // Botones tipo "Empezar a leer" / "Último capítulo" no son capítulos si ya hay lista real
  const real = out.filter(c => !c.cta);
  if (real.length) out = real;
  else out.forEach((c, i) => { if (!c.num) c.num = String(i + 1); });
  out.forEach(c => { delete c.cta; });
  return out;
}

async function madaraChapters(doc, workUrl, source) {
  const base = workUrl.replace(/\/?$/, '/');
  const tries = [];
  tries.push(() => Z.call('web.post', { url: base + 'ajax/chapters/', body: '' }));
  const idEl = doc.querySelector('#manga-chapters-holder[data-id], .rating-post-id[value], [data-post-id], input.rating-post-id');
  const id = idEl && (idEl.getAttribute('data-id') || idEl.getAttribute('value') || idEl.getAttribute('data-post-id'));
  if (id) {
    const origin = new URL(workUrl).origin;
    tries.push(() => Z.call('web.post', { url: origin + '/wp-admin/admin-ajax.php', body: 'action=manga_get_chapters&manga=' + encodeURIComponent(id) }));
    tries.push(() => Z.call('web.fetch', { url: origin + '/wp-admin/admin-ajax.php', page: workUrl, body: 'action=manga_get_chapters&manga=' + encodeURIComponent(id) }));
  }
  tries.push(() => Z.call('web.fetch', { url: base + 'ajax/chapters/', page: workUrl, body: '' }));
  for (const t of tries) {
    try {
      const r = await t();
      if (!r || r.status < 200 || r.status >= 400 || !r.body) continue;
      const list = parseChapters(new DOMParser().parseFromString(r.body, 'text/html'), workUrl, source, workUrl);
      if (list.length) return list;
    } catch { }
  }
  return [];
}
function chapSort(list) {
  const n = c => { const v = parseFloat(c.num); return isNaN(v) ? Infinity : v; };
  const seen = new Set();
  return list.filter(c => !seen.has(c.id) && seen.add(c.id)).sort((a, b) => n(a) - n(b));
}
async function openWebManga(e) {
  const x = WEB_SOURCES[e.provider];
  const body = showDetail('MANGA · ' + x.name); body.append(loading());
  try {
    if (x.api === 'olympus') { await olyOpen(e, body); return; }
    let r = await webDoc(e.url, e.provider), chapters = parseChapters(r.doc, r.url, e.provider, e.url);
    if (r.doc.querySelector('#manga-chapters-holder, .wp-manga-chapter, [class*="wp-manga"]')) {
      const more = await madaraChapters(r.doc, e.url, e.provider);
      if (more.length > chapters.length) chapters = more;
    }
    if (!chapters.length && !r.rendered) { r = await webDoc(e.url, e.provider, { render: true, wait: 12000 }); chapters = parseChapters(r.doc, r.url, e.provider, e.url); }
    const d = r.doc;
    const title = cleanTitle(firstText(d, ['.post-title h1', '.post-title', '.manga-title h1', 'h1'])) || e.title;
    const og = d.querySelector('meta[property="og:image"]');
    const rawCover = e.rawCover || (og && og.getAttribute('content')) || coverIn(d.querySelector('.summary_image, .thumb, .manga-cover, [class*="cover"], main') || d.body, r.url);
    const cover = rawCover ? wimg(absUrl(rawCover, r.url), x.home) : e.cover;
    const ogd = d.querySelector('meta[property="og:description"], meta[name="description"]');
    const desc = firstText(d, ['.description-summary', '.summary__content', '.manga-excerpt', '.entry-content[itemprop="description"]', '[class*="synopsis"]', '[class*="sinopsis"]', '[class*="description"]']) || (ogd && ogd.getAttribute('content')) || '';
    const tags = [...new Set([...d.querySelectorAll('.genres-content a, .manga-genres a, .genres a, .mgen a, [class*="genre"] a, [class*="genero"] a')].map(t => t.textContent.trim()).filter(t => t && t.length < 30))];
    body.textContent = '';
    chapters = chapSort(chapters);
    if (!chapters.length) { healthNote(e.provider, false, 'Sin capítulos: ' + e.title); body.append(empty('No se encontraron capítulos en esta fuente para esta obra.')); return; }
    healthNote(e.provider, true);
    renderMangaDetail(body, { key: 'web:' + e.url, src: 'web', title, cover, url: e.url, provider: e.provider },
      { desc, tags, info: [x.name], link: e.url }, chapters);
  } catch (err) { healthNote(e.provider, false, err); body.textContent = ''; body.append(errorBox(err, () => openWebManga(e))); }
}

const NOT_READER = 'header, footer, nav, aside, [class*="related"], [class*="recom"], [class*="popular"], [class*="sidebar"], [class*="similar"], [class*="card"], [class*="slider"], [class*="carousel"], [class*="comment"]';
function chapterImgs(doc, base, source) {
  // Portadas de otras obras presentes en la página (recomendados, populares...) -> se excluyen
  const excl = new Set(parseWebCards(doc, base, source).map(x => x.rawCover).filter(Boolean));
  const og = doc.querySelector('meta[property="og:image"]'); if (og) excl.add(absUrl(og.getAttribute('content'), base));
  const valid = n => {
    const u = absUrl(imgSrc(n), base);
    if (!u || u.startsWith('data:') || BAD_IMG.test(u) || /(cover|portada|thumb|poster)/i.test(u) || excl.has(u)) return null;
    const a = n.closest('a[href]');
    if (a) { try { const pth = new URL(absUrl(a.getAttribute('href'), base)).pathname; if (WORK_RX.test(pth) && !CHAP_RX.test(pth)) return null; } catch {} }
    const w = parseInt(n.getAttribute('width') || '0', 10); if (w && w < 300) return null;
    if (n.closest(NOT_READER)) return null;
    return u;
  };
  const uniq = a => [...new Set(a)];
  const strict = '.reading-content img, .chapter-content img, .page-break img, .reader-area img, #readerarea img, img.wp-manga-chapter-img, [class*="reader"] img, [id*="reader"] img, [class*="viewer"] img, [class*="chapter-image"] img, [class*="chapter-img"] img';
  const out = uniq([...doc.querySelectorAll(strict)].map(valid).filter(Boolean));
  if (out.length >= 2) return out;
  // Sin contenedor conocido: el lector es el bloque con más imágenes seguidas (hermanas)
  const groups = new Map();
  for (const n of doc.querySelectorAll('img')) {
    const u = valid(n); if (!u) continue;
    let el = n; while (el.parentElement && el.parentElement.children.length === 1 && el.parentElement !== doc.body) el = el.parentElement;
    const g = el.parentElement || doc.body;
    if (!groups.has(g)) groups.set(g, []); groups.get(g).push(u);
  }
  let best = [];
  for (const arr of groups.values()) if (arr.length > best.length) best = arr;
  best = uniq(best);
  return best.length >= 2 ? best : out;
}
async function webChapterImages(c) {
  if (String(c.id).startsWith('olympus:')) return olyPages(c);
  let r = await webDoc(c.id, c.provider), imgs = chapterImgs(r.doc, r.url, c.provider);
  if (imgs.length < 2 && !r.rendered) { r = await webDoc(c.id, c.provider, { render: true, wait: 16000 }); imgs = chapterImgs(r.doc, r.url, c.provider); }
  if (!imgs.length) {
    const txt = (r.doc.body ? r.doc.body.textContent : '').replace(/\s+/g, ' ');
    if (txt.length > 4000) throw new Error('Este capítulo es de texto (novela), no tiene páginas de imagen.');
  }
  return imgs.map(u => wimg(u, WEB_SOURCES[c.provider].home));
}
async function webPagesFn(c) { const urls = await ConnectorHub.pages(c); if (!urls.length) throw new Error('No se pudieron extraer páginas de este capítulo.'); return { urls }; }

/* ═══════════════ V55 · Adaptadores específicos por motor ═══════════════ */
/* V78 · Número de capítulo: se toma del propio enlace o de su fila (li/tr), nunca de un contenedor grande:
   antes, en ZonaTMO todas las filas heredaban el texto de la lista entera y salían números repetidos. */
const CH_NUM_RX=/(?:cap[ií]tulo|chapter|cap\.?|ch\.?|episodio)\s*#?\s*(\d+(?:\.\d+)?)/i;
const VOL_NUM_RX=/(?:tomo|volumen|vol\.?)\s*#?\s*(\d+(?:\.\d+)?)/i;
function rowOf(a){
  const r=a.closest('li,tr,[class*="chapter-item"],[class*="chapter_item"],[class*="upload-link"],[class*="capitulo-item"]');
  if(r&&(r.textContent||'').length<600)return r;
  return a.parentElement&&(a.parentElement.textContent||'').length<300?a.parentElement:a;
}
function headerFor(a){
  // ZonaTMO: cada capítulo es un bloque con su título (h4) y debajo los enlaces de cada grupo de scan
  const blk=a.closest('li.list-group-item, .chapter-list li, [class*="chapters"] > li, .card');
  if(blk){const h=blk.querySelector('h4,h5,h3,.btn-collapse,[class*="title"]');if(h&&(h.textContent||'').length<200)return h.textContent;}
  return '';
}
function sourceChapterAnchors(doc, base, source, workUrl) {
  const out=[],seen=new Set();
  for(const a of doc.querySelectorAll('a[href]')){
    const url=absUrl(a.getAttribute('href'),base); if(!url||seen.has(url))continue;
    let u;try{u=new URL(url)}catch{continue}
    if(source==='zdef01' && !u.hostname.endsWith('lectovela.com'))continue;
    if(source==='zdef04' && !u.hostname.endsWith('zonatmo.net'))continue;
    if(a.closest('header,nav,footer,aside,[class*="related"],[class*="recom"],[class*="popular"],[class*="sidebar"]'))continue;
    const own=cleanTitle(a.textContent||''),row=cleanTitle(rowOf(a).textContent||''),head=cleanTitle(headerFor(a));
    let num='',vol='';
    for(const t of [own,head,row]){const m=CH_NUM_RX.exec(t);if(m){num=m[1];break;}}
    if(!num){const mp=/(?:capitulo|capítulo|chapter|cap|ch)[-_\/]?(\d+(?:\.\d+)?)/i.exec(u.pathname);if(mp)num=mp[1];}
    if(!num){for(const t of [own,head,row]){const m=VOL_NUM_RX.exec(t);if(m){vol=m[1];break;}}}
    const isReadLink=/\/(view_uploads|viewer|leer|read|reader|capitulo|chapter)\b/i.test(u.pathname);
    if(!num&&!(vol&&isReadLink))continue;
    if(num&&String(num).replace('.','').length>5)continue;
    seen.add(url);
    out.push(num?{id:url,num:String(parseFloat(num)),title:'',chapter:String(parseFloat(num)),web:true,provider:source}
               :{id:url,num:'',vol,title:'Tomo '+vol,chapter:'Tomo '+vol,web:true,provider:source});
  }
  // Varios grupos de scan suben el mismo capítulo: se deja uno por número (el primero de la lista)
  const byNum=new Map();
  for(const c of out){const k=c.num?'c'+c.num:'v'+c.vol;if(!byNum.has(k))byNum.set(k,c);}
  return chapSort([...byNum.values()]);
}
async function renderedAllChapters(e, source, wait=30000){
  const variants=source==='zdef04'?[e.url,e.url+'?order=asc',e.url+'?ordenar=asc']:[e.url+'?ordenar=asc',e.url];
  let best=[];
  for(const url of variants){
    try{const r=await webDoc(url,source,{render:true,wait});const rows=sourceChapterAnchors(r.doc,r.url,source,e.url);if(rows.length>best.length)best=rows;}catch{}
  }
  return best;
}
async function lectovelaOpen(e,body){
  const r=await webDoc(e.url,'zdef01',{render:true,wait:30000});
  let ch=sourceChapterAnchors(r.doc,r.url,'zdef01',e.url);
  if(ch.length<3){const ajax=await madaraChapters(r.doc,e.url,'zdef01');if(ajax.length>ch.length)ch=ajax;}
  const d=r.doc, title=cleanTitle(firstText(d,['h1','.post-title']))||e.title, og=d.querySelector('meta[property="og:image"]'), raw=e.rawCover||(og&&og.content)||'';
  const desc=firstText(d,['.description-summary','.summary__content','[class*="sinopsis"]','[class*="description"]']);
  body.textContent='';if(!ch.length){body.append(empty('Lectovela no devolvió enlaces de capítulos.'));return;}
  renderMangaDetail(body,{key:'web:'+e.url,src:'web',title,cover:raw?wimg(absUrl(raw,r.url),WEB_SOURCES.zdef01.home):e.cover,url:e.url,provider:'zdef01'}, {desc,tags:[],info:['Lectovela · '+ch.length+' capítulos'],link:e.url},chapSort(ch));
}
async function zonaOpen(e,body){
  let staticR=null, renderR=null, ch=[];
  // ZonaTMO publica en el HTML de la ficha una lista completa de capítulos. El WebView puede virtualizarla,
  // por eso primero usamos HTML estático y luego unimos el DOM renderizado.
  try { staticR=await webDoc(e.url,'zdef04',{render:false}); ch=sourceChapterAnchors(staticR.doc,staticR.url,'zdef04',e.url); } catch{}
  try { renderR=await webDoc(e.url,'zdef04',{render:true,wait:30000}); const x=sourceChapterAnchors(renderR.doc,renderR.url,'zdef04',e.url); ch=chapSort([...ch,...x]); } catch{}
  const r=staticR||renderR;if(!r)throw new Error('ZonaTMO no respondió.');
  { const byNum=new Map(); for(const c of ch){const k=c.num?'c'+c.num:'v'+c.vol;if(!byNum.has(k))byNum.set(k,c);} ch=chapSort([...byNum.values()]); }
  const text=(r.doc.body&&r.doc.body.textContent)||'';const declared=+( (/([0-9]{2,4})\s*(?:cap[ií]tulos|chapters)/i.exec(text)||[])[1]||0 );
  const title=cleanTitle(firstText(r.doc,['h1']))||e.title,og=r.doc.querySelector('meta[property="og:image"]'),raw=e.rawCover||(og&&og.content)||'';
  body.textContent='';if(!ch.length){healthNote('zdef04',false,'Sin capítulos: '+e.title);body.append(empty('ZonaTMO no devolvió capítulos reconocibles.'));return;}healthNote('zdef04',true);
  if(declared>1&&ch.length===1){healthNote('zdef04',false,'Solo 1 de '+declared+' capítulos: '+e.title);body.append(errorBox(new Error('ZonaTMO declara '+declared+' capítulos, pero solo se reconoció 1. Pulsa «DIAGNÓSTICO DE LA ÚLTIMA OBRA» en Ajustes → Estado de conectores y envíalo.'),()=>zonaOpen(e,body)));return;}
  renderMangaDetail(body,{key:'web:'+e.url,src:'web',title,cover:raw?wimg(absUrl(raw,r.url),WEB_SOURCES.zdef04.home):e.cover,url:e.url,provider:'zdef04'}, {desc:'',tags:[],info:['ZonaTMO · '+ch.length+(declared?' de '+declared:'')+' capítulos'],link:e.url},ch);
}
async function madaraSearchStrict(source,q){
  const rows=await webSearch(source,q), nq=normTxt(q);
  const qw=nq.split(' ').filter(w=>w.length>2), need=Math.max(1,Math.ceil(qw.length*.6));
  const seen=new Set();
  return rows.filter(x=>{
    if(/(novela|novel)/i.test(x.title)||/\/(novela|novelas|novel|novels|light-novel)\//i.test(x.url||''))return false;
    if(!q)return true; const t=normTxt(x.title), hit=qw.filter(w=>t.includes(w)).length;
    if(!(t.includes(nq)||hit>=need))return false;
    const k=(x.url||'').replace(/[?#].*$/,'').replace(/\/$/,''); if(seen.has(k))return false; seen.add(k); return true;
  }).slice(0,40);
}
async function robustWebPages(c){
  const r=await webDoc(c.id,c.provider,{render:true,wait:24000});
  let imgs=chapterImgs(r.doc,r.url,c.provider);
  // En lectores Madara priorizar exclusivamente imágenes dentro del bloque de lectura.
  const strict=[...r.doc.querySelectorAll('.reading-content img,.reader-area img,#readerarea img,.page-break img,[class*="chapter-content"] img')]
    .map(n=>absUrl(imgSrc(n),r.url)).filter(u=>u&&!BAD_IMG.test(u));
  if(strict.length>=2)imgs=[...new Set(strict)];
  return imgs.map(u=>wimg(u,WEB_SOURCES[c.provider].home));
}


/* ═══════ V57 · Replacement connectors ═══════ */
async function currentSearch(source,q){
 const x=WEB_SOURCES[source];
 if(source==='znew03'){
  const nq=normTxt(q),qw=nq.split(' ').filter(w=>w.length>2),need=Math.max(1,Math.ceil(qw.length*.6)),out=[],seen=new Set();
  const urls=q?[
    'https://www.leercapitulo.co/manga/?s='+encodeURIComponent(q),
    'https://www.leercapitulo.co/?s='+encodeURIComponent(q),
    'https://www.leercapitulo.co/manga/?buscar='+encodeURIComponent(q),
    'https://www.leercapitulo.co/manga/?q='+encodeURIComponent(q)
  ]:['https://www.leercapitulo.co/manga/?sort=az&page=1'];
  for(const url of urls){
   try{
    const r=await webDoc(url,source,{render:true,wait:6500});
    const links=[...r.doc.querySelectorAll('a[href*="/manga/"]')];
    for(const a of links){
     const u=absUrl(a.getAttribute('href'),r.url);if(!u)continue;let pu;try{pu=new URL(u)}catch{continue}
     if(!pu.hostname.endsWith('leercapitulo.co'))continue;const seg=pu.pathname.split('/').filter(Boolean);if(seg.length<3||seg[0]!=='manga')continue;
     const key=pu.origin+pu.pathname.replace(/\/+$/,'');if(seen.has(key))continue;
     const box=a.closest('article,.lc-card,.card,[class*="manga"],[class*="item"],li,div')||a;
     const txt=cleanTitle(a.getAttribute('title')||a.textContent||firstText(box,['.lc-card-name','h1','h2','h3','h4','[class*="title"]','[class*="name"]'])||'');
     const slug=decodeURIComponent(seg[seg.length-1]||'').replace(/[-_]+/g,' '),candidate=txt||slug,nt=normTxt(candidate+' '+slug),hit=qw.filter(w=>nt.includes(w)).length;
     if(q&&!(nt.includes(nq)||hit>=need))continue;seen.add(key);const raw=coverIn(box,r.url);out.push({src:'web',provider:source,url:key+'/',title:candidate||slug,rawCover:raw,cover:wimg(raw,x.home),sub:x.name});
    }
    if(out.length)break;
   }catch{}
  }
  return out.slice(0,40);
 }
 return madaraSearchStrict(source,q);
}
async function replacementOpen(e){
 const x=WEB_SOURCES[e.provider],body=showDetail('MANGA · '+x.name);body.append(loading());
 try{
  const r=await webDoc(e.url,e.provider,{render:true,wait:20000}),d=r.doc;let ch=[];
  if(e.provider==='znew03'){
    const anchors=[...d.querySelectorAll('#chapterList a[href],a.lc-chapter-row[href],a[href*="/capitulo"],a[href*="/chapter"]')];
    const seen=new Set();
    for(const a of anchors){const u=absUrl(a.getAttribute('href'),r.url),txt=cleanTitle(a.textContent||a.getAttribute('title')||''),path=(u||'').split(/[?#]/)[0],m=/(?:cap[ií]tulo|chapter|cap\.?)\s*#?\s*(\d+(?:\.\d+)?)/i.exec(txt+' '+path)||/(?:capitulo|chapter|cap)[-_\/]?(\d+(?:\.\d+)?)/i.exec(path);if(u&&m&&!seen.has(u)){seen.add(u);ch.push({id:u,num:m[1],title:'',chapter:m[1],web:true,provider:e.provider});}}
  }
  else{ch=parseChapters(d,r.url,e.provider,e.url);const ajax=await madaraChapters(d,e.url,e.provider);if(ajax.length>ch.length)ch=ajax;}
  ch=chapSort(ch);const title=cleanTitle(firstText(d,['h1','.post-title','.manga-title h1']))||e.title,og=d.querySelector('meta[property="og:image"]'),raw=e.rawCover||(og&&og.content)||coverIn(d.body,r.url),desc=firstText(d,['.description-summary','.summary__content','[class*="synopsis"]','[class*="description"]']);
  let declared=0;if(e.provider==='znew03'){const pageText=(d.body?.innerText||'').replace(/\s+/g,' '),dm=/Cap[ií]tulos?\s+(\d{1,5})/i.exec(pageText);if(dm)declared=+dm[1];}
  body.textContent='';if(!ch.length){healthNote(e.provider,false,'Sin capítulos: '+e.title);body.append(empty(x.name+' no devolvió capítulos reconocibles.'));return;}healthNote(e.provider,true);
  const workUrl=r.url||e.url;
  renderMangaDetail(body,{key:'web:'+workUrl,src:'web',title,cover:raw?wimg(absUrl(raw,r.url),x.home):e.cover,url:workUrl,provider:e.provider},{desc,tags:[],info:[x.name+' · '+ch.length+' capítulos detectados'+(declared?' · '+declared+' declarados por la web':'')],link:workUrl,sourceName:x.name},ch);
 }catch(err){healthNote(e.provider,false,err);body.textContent='';body.append(errorBox(err,()=>replacementOpen(e)));}
}
async function replacementPages(c){
 const x=WEB_SOURCES[c.provider],r=await webDoc(c.id,c.provider,{render:true,wait:24000});let imgs=[];
 if(c.provider==='znew03')imgs=[...r.doc.querySelectorAll('#lcPages img')].map(n=>absUrl(n.getAttribute('data-src')||n.getAttribute('src'),r.url)).filter(Boolean);else imgs=chapterImgs(r.doc,r.url,c.provider);
 if(imgs.length<2){const strict=[...r.doc.querySelectorAll('.reading-content img,.reader-area img,#readerarea img,.page-break img')].map(n=>absUrl(imgSrc(n),r.url)).filter(Boolean);if(strict.length>imgs.length)imgs=strict;}
 return [...new Set(imgs)].map(u=>wimg(u,x.home));
}

/* ═══════════════ V54 · Arquitectura unificada de conectores ═══════════════
Cada fuente implementa el mismo contrato: search, open, pages y health.
Los conectores pueden usar API, HTML/Madara o WebView renderizado sin cambiar la Biblioteca. */
class SourceConnector {
  constructor(def) {
    Object.assign(this, def);
    this.failures = 0; this.lastError = ''; this.lastOk = 0; this.disabledUntil = 0;
    this.cache = new Map();
  }
  key(op, arg) { return op + ':' + JSON.stringify(arg || ''); }
  getCached(k, ms) { const x=this.cache.get(k); return x && Date.now()-x.at<ms ? structuredClone(x.value) : null; }
  save(k,v) { this.cache.set(k,{at:Date.now(),value:structuredClone(v)}); return v; }
  async run(op, arg, fn, cacheMs=0) {
    if (Date.now()<this.disabledUntil) throw new Error(this.name+' está temporalmente en pausa tras varios fallos. Reintenta en unos segundos.');
    const k=this.key(op,arg); if(cacheMs){const v=this.getCached(k,cacheMs);if(v)return v;}
    let last;
    for(let attempt=0;attempt<2;attempt++){
      try{const v=await fn(attempt);this.failures=0;this.lastError='';this.lastOk=Date.now();return cacheMs?this.save(k,v):v;}
      catch(e){last=e;await new Promise(r=>setTimeout(r,500*(attempt+1)));}
    }
    this.failures++;this.lastError=String(last&&last.message||last);this.lastFail=Date.now();
    if(this.failures>=3)this.disabledUntil=Date.now()+15000;
    throw last;
  }
  note(ok,err){if(ok){this.failures=0;this.lastError='';this.lastOk=Date.now();}else{this.failures++;this.lastError=String(err&&err.message||err||'Error');this.lastFail=Date.now();}}
  health(){return {id:this.id,name:this.name,kind:this.kind,capabilities:this.capabilities,ok:!this.lastError,lastOk:this.lastOk,error:this.lastError,failures:this.failures,lastFail:this.lastFail||0};}
}
const CONNECTORS = new Map();
function registerConnector(def){const c=new SourceConnector(def);CONNECTORS.set(c.id,c);return c;}
function connectorFor(id){const c=CONNECTORS.get(id);if(!c)throw new Error('No existe conector para '+id);return c;}

// Fuentes nativas también forman parte del registro. Sus pantallas actuales conservan su flujo optimizado.
registerConnector({id:'mangadex',name:'MangaDex',kind:'native-api',types:['manga'],capabilities:{search:true,details:true,chapters:true,pages:true}});
registerConnector({id:'myanimelist',name:'MyAnimeList',kind:'mal-catalog',types:['anime','donghua'],capabilities:{search:true,details:true,episodes:false,stream:false}});
registerConnector({id:'zdef12',name:'Crunchyroll',kind:'official-video',types:['anime'],capabilities:{search:true,details:true,episodes:true,stream:false}});

// Manga/manhwa: contrato completo. Olympus usa API; ZonaTMO, MHScans y LeerCapitulo tienen adaptadores propios;
// las fuentes Madara usan HTML + AJAX de capítulos y WebView como respaldo.
registerConnector({id:'zdef01',name:'Lectovela',kind:'madara',types:['manga'],capabilities:{search:true,details:true,chapters:true,pages:true},
 search:q=>madaraSearchStrict('zdef01',q),open:e=>{const b=showDetail('MANGA · Lectovela');b.append(loading());return lectovelaOpen(e,b)},pages:c=>robustWebPages(c)});
registerConnector({id:'zdef02',name:'VerManhwa',kind:'madara',types:['manga'],capabilities:{search:true,details:true,chapters:true,pages:true},
 search:q=>madaraSearchStrict('zdef02',q),open:e=>openWebManga(e),pages:c=>robustWebPages(c)});
registerConnector({id:'zdef03',name:'ManhwaWeb',kind:'rendered-madara',types:['manga'],capabilities:{search:true,details:true,chapters:true,pages:true},
 search:q=>madaraSearchStrict('zdef03',q),open:e=>openWebManga(e),pages:c=>robustWebPages(c)});
registerConnector({id:'zdef04',name:'ZonaTMO',kind:'html-ajax',types:['manga'],capabilities:{search:true,details:true,chapters:true,pages:true},
 search:q=>webSearch('zdef04',q),open:e=>{const b=showDetail('MANGA · ZonaTMO');b.append(loading());return zonaOpen(e,b)},pages:c=>robustWebPages(c)});
registerConnector({id:'znew02',name:'MHScans',kind:'madara-custom',types:['manga'],capabilities:{search:true,details:true,chapters:true,pages:true}, search:q=>currentSearch('znew02',q),open:e=>replacementOpen(e),pages:c=>replacementPages(c)});
registerConnector({id:'znew03',name:'LeerCapitulo',kind:'direct-reader',types:['manga'],capabilities:{search:true,details:true,chapters:true,pages:true}, search:q=>currentSearch('znew03',q),open:e=>replacementOpen(e),pages:c=>replacementPages(c)});
registerConnector({id:'zdef06',name:'OlympusXYZ',kind:'api',types:['manga'],capabilities:{search:true,details:true,chapters:true,pages:true},
 search:q=>olySearch(q),open:e=>openWebManga(e),pages:c=>webChapterImages(c)});

// Anime/donghua quedan registrados desde ahora bajo el mismo contrato. La interfaz usa MyAnimeList
// para metadatos; estos adaptadores se preparan para incorporar episodios/reproductor sin tocar el resto.
for(const d of [
 ['zdef07','TioAnime','anime'],['zdef08','JKAnime','anime'],['zdef09','AnimeFLV','anime'],
 ['zdef10','TioDonghua','donghua'],['zdef11','MundoDonghua','donghua']])
 registerConnector({id:d[0],name:d[1],kind:'video-pending',types:[d[2]],capabilities:{search:false,details:false,episodes:false,stream:false},
  search:async()=>{throw new Error('El conector de '+d[1]+' está registrado, pero la extracción de episodios aún no está habilitada.');}});


/* V71 · Registro de salud: errores que las pantallas capturan (y por tanto no llegan a run()) */
function healthNote(id, ok, err) { const c = CONNECTORS.get(id); if (c) c.note(ok, err); }
const ANIME_HEALTH = new Map();   // nombre del proveedor de anime/donghua -> { ok, error, lastOk, lastFail, checks }
function animeHealth(site, ok, err) {
  const x = ANIME_HEALTH.get(site) || { ok: true, error: '', lastOk: 0, lastFail: 0, checks: 0 };
  x.checks++; if (ok) { x.ok = true; x.error = ''; x.lastOk = Date.now(); } else { x.ok = false; x.error = err; x.lastFail = Date.now(); }
  ANIME_HEALTH.set(site, x);
}

let LAST_WORK=null;
/* V78 · Diagnóstico de la última obra de manga abierta: HTML estático (crudo) y renderizado */
async function saveWorkDiagnostic(){
  if(!LAST_WORK)throw new Error('Abre primero una obra de manga desde una fuente web');
  const {provider,url,title}=LAST_WORK,name=(WEB_SOURCES[provider]&&WEB_SOURCES[provider].name||provider).replace(/\W+/g,''),stamp=Date.now().toString(36);
  let st='';try{const r=await Z.call('web.get',{url});st=(r&&r.body)||'';await Z.call('diag.save',{name:`manga_${name}_${stamp}_estatico.html`,text:'<!-- '+url+' · estado '+(r&&r.status)+' -->\n'+st});}catch(e){await Z.call('diag.save',{name:`manga_${name}_${stamp}_estatico.txt`,text:'ERROR: '+(e.message||e)});}
  let rd='';try{const r=await Z.call('web.render',{url,wait:20000});rd=(r&&r.body)||'';await Z.call('diag.save',{name:`manga_${name}_${stamp}_renderizado.html`,text:'<!-- '+url+' -->\n'+rd});}catch(e){await Z.call('diag.save',{name:`manga_${name}_${stamp}_renderizado.txt`,text:'ERROR: '+(e.message||e)});}
  const rows=[];for(const [k,html] of [['estatico',st],['renderizado',rd]]){if(!html)continue;const d=new DOMParser().parseFromString(html,'text/html');const ch=sourceChapterAnchors(d,url,provider,url);rows.push(k+': '+ch.length+' capítulos reconocidos'+(ch.length?' (del '+(ch[0].num||ch[0].chapter)+' al '+(ch[ch.length-1].num||ch[ch.length-1].chapter)+')':''));}
  await Z.call('diag.save',{name:`manga_${name}_${stamp}_resumen.txt`,text:`Obra: ${title}\nFuente: ${name}\nURL: ${url}\n\n`+rows.join('\n'),open:true});
}
const ConnectorHub={
 async search(id,q){const c=connectorFor(id);return c.run('search',q,()=>c.search(q),2*60*1000);},
 async open(e){LAST_WORK={provider:e.provider,url:e.url,title:e.title};const c=connectorFor(e.provider);return c.run('open',e.url,()=>c.open(e));},
 async pages(ch){const c=connectorFor(ch.provider);return c.run('pages',ch.id,()=>c.pages(ch),24*60*60*1000);},
 health(){return [...CONNECTORS.values()].map(c=>c.health());},
 clear(id){if(id)connectorFor(id).cache.clear();else for(const c of CONNECTORS.values())c.cache.clear();}
};

/* ═══════════════ MangaDex ═══════════════ */
const MD = 'https://api.mangadex.org';
const RATING = ['safe', 'suggestive'];

function toQuery(p) {
  const parts = [];
  for (const [k, v] of Object.entries(p)) {
    if (v == null || v === '') continue;
    if (Array.isArray(v)) v.forEach(x => parts.push(encodeURIComponent(k + '[]') + '=' + encodeURIComponent(x)));
    else parts.push(encodeURIComponent(k) + '=' + encodeURIComponent(v));
  }
  return parts.join('&');
}

async function mdGet(path, params) {
  const url = MD + path + (params ? '?' + toQuery(params) : '');
  const r = await Z.call('net.get', { url });
  if (r.status === 429) throw new Error('MangaDex: demasiadas peticiones, espera unos segundos');
  if (r.status >= 400) {
    let detail = '';
    try { detail = JSON.parse(r.body).errors.map(e => e.detail || e.title).join('; '); } catch { /* sin detalle */ }
    throw new Error(`MangaDex respondió ${r.status}${detail ? ': ' + detail : ''}`);
  }
  return JSON.parse(r.body);
}

function mdTitle(a) {
  const t = a.title || {};
  return t.en || t['ja-ro'] || t['es-la'] || t.es || Object.values(t)[0] || 'Sin título';
}

function mdDesc(a) {
  const d = a.description || {};
  return stripMarkdown(d['es-la'] || d.es || d.en || Object.values(d)[0] || '');
}

function mdCover(m, size = 256) {
  const rel = (m.relationships || []).find(r => r.type === 'cover_art');
  const f = rel && rel.attributes && rel.attributes.fileName;
  return f ? media.img(`https://uploads.mangadex.org/covers/${m.id}/${f}.${size}.jpg`) : '';
}

const MD_STATUS = { ongoing: 'En publicación', completed: 'Completado', hiatus: 'En pausa', cancelled: 'Cancelado' };

function mdSearch(q, sort, offset) {
  const p = {
    limit: 30, offset, includes: ['cover_art'], contentRating: RATING,
    availableTranslatedLanguage: S.settings.langs, hasAvailableChapters: 'true'
  };
  if (q) { p.title = q; p['order[relevance]'] = 'desc'; } else p[`order[${sort}]`] = 'desc';
  return mdGet('/manga', p);
}

async function mdChapters(id, langs = S.settings.langs) {
  const out = [];
  let offset = 0, total = 1;
  while (offset < total && offset < 10000) {
    const r = await mdGet(`/manga/${id}/feed`, {
      limit: 500, offset, translatedLanguage: langs,
      'order[volume]': 'asc', 'order[chapter]': 'asc', includes: ['scanlation_group']
    });
    total = r.total;
    offset += r.limit || 500;
    for (const c of r.data) {
      const a = c.attributes;
      const g = (c.relationships || []).find(x => x.type === 'scanlation_group');
      out.push({
        id: c.id, num: a.chapter, vol: a.volume, title: a.title || '', lang: a.translatedLanguage,
        pages: a.pages, ext: a.externalUrl || null, group: g && g.attributes ? g.attributes.name : '',
        date: a.readableAt || a.publishAt
      });
    }
    if (!r.data.length) break;
    if (offset < total) await sleep(220);
  }
  return out;
}

function sortChapters(list) {
  const n = c => { const v = parseFloat(c.num); return Number.isFinite(v) ? v : Infinity; };
  return list.map((c, i) => [c, i]).sort((a, b) => (n(a[0]) - n(b[0])) || (a[1] - b[1])).map(x => x[0]);
}

/** Quita capítulos que solo enlazan a webs externas y deja una versión por número (idioma preferido, más páginas). */
function pickChapters(all) {
  let list = S.settings.hideExternal ? all.filter(c => !c.ext) : all.slice();
  if (!S.settings.oneVersion) return list;
  const langRank = c => { const i = S.settings.langs.indexOf(c.lang); return i < 0 ? 99 : i; };
  const better = (a, b) => (a.ext ? 1 : 0) - (b.ext ? 1 : 0) || langRank(a) - langRank(b) || (b.pages || 0) - (a.pages || 0);
  const best = new Map();
  for (const c of list) {
    if (c.num == null || c.num === '') continue;
    const cur = best.get(c.num);
    if (!cur || better(c, cur) < 0) best.set(c.num, c);
  }
  return list.filter(c => c.num == null || c.num === '' || best.get(c.num) === c);
}

function chLabel(c) {
  if (c.type) return c.title;
  const parts = [];
  if (c.vol) parts.push('Vol. ' + c.vol);
  parts.push(c.num ? 'Cap. ' + c.num : 'Oneshot');
  return parts.join(' ') + (c.title ? ' — ' + c.title : '');
}

async function mdRawPages(chId) {
  const r = await mdGet('/at-home/server/' + chId);
  const saver = S.settings.dataSaver;
  const files = saver ? r.chapter.dataSaver : r.chapter.data;
  if (!files || !files.length) throw new Error('Este capítulo no tiene páginas en MangaDex');
  return files.map(f => `${r.baseUrl}/${saver ? 'data-saver' : 'data'}/${r.chapter.hash}/${f}`);
}

/* ═══════════════ Catálogo de anime (MyAnimeList vía Jikan; consultas con forma heredada) ═══════════════ */
const AL_CARD = 'id title{romaji english native} coverImage{large} format episodes status countryOfOrigin averageScore season seasonYear nextAiringEpisode{episode airingAt timeUntilAiring}';
const Q_BROWSE = `query($page:Int,$search:String,$sort:[MediaSort],$country:CountryCode,$season:MediaSeason,$year:Int){Page(page:$page,perPage:30){pageInfo{hasNextPage} media(type:ANIME,isAdult:false,search:$search,sort:$sort,countryOfOrigin:$country,season:$season,seasonYear:$year){${AL_CARD}}}}`;
const Q_MEDIA = `query($id:Int){Media(id:$id){${AL_CARD} bannerImage description(asHtml:false) genres duration siteUrl startDate{year month day} studios(isMain:true){nodes{name}} externalLinks{site url type language} streamingEpisodes{title url site} trailer{id site} relations{edges{relationType node{${AL_CARD}}}}}}`;
const Q_SAVE_LIST = `mutation($mediaId:Int,$status:MediaListStatus,$progress:Int,$score:Float){SaveMediaListEntry(mediaId:$mediaId,status:$status,progress:$progress,score:$score){id status progress score}}`;
const Q_DELETE_LIST = `mutation($id:Int){DeleteMediaListEntry(id:$id){deleted}}`;
const Q_LIST_ENTRY = `query($mediaId:Int){MediaList(mediaId:$mediaId,type:ANIME){id status progress score}}`;
const Q_IDS = `query($ids:[Int]){Page(perPage:50){media(id_in:$ids){${AL_CARD}}}}`;
const Q_AIRING = 'query($page:Int,$from:Int,$to:Int,$ids:[Int]){Page(page:$page,perPage:50){pageInfo{hasNextPage} airingSchedules(airingAt_greater:$from,airingAt_lesser:$to,mediaId_in:$ids,sort:TIME){airingAt episode media{id isAdult countryOfOrigin title{romaji english native} coverImage{medium}}}}}';
const Q_AIRING_ALL = 'query($page:Int,$from:Int,$to:Int){Page(page:$page,perPage:50){pageInfo{hasNextPage} airingSchedules(airingAt_greater:$from,airingAt_lesser:$to,sort:TIME){airingAt episode media{id isAdult countryOfOrigin title{romaji english native} coverImage{medium}}}}}';
const Q_VIEWER = 'query{Viewer{id name avatar{medium}}}';
const Q_MYLIST = `query($userId:Int){MediaListCollection(userId:$userId,type:ANIME){lists{entries{status progress score media{${AL_CARD}}}}}}`;

/* ═══ V72 · Catálogo MyAnimeList robusto ═══
   1) Jikan (API REST de datos públicos de MAL) con cola: máx. ~2 peticiones/s, tiempo límite 15 s,
      reintento espaciado ante 429/5xx. Si no responde, se marca caído 5 min.
   2) Plan B: páginas públicas de myanimelist.net leídas con la consulta segura (sin WebView, sin scripts).
   3) Caché: 10 min en memoria + última página guardada para mostrarla al instante. */
const MAL_API='https://api.jikan.moe/v4', MAL_WEB='https://myanimelist.net';
const MAL_SEASON={winter:'WINTER',spring:'SPRING',summer:'SUMMER',fall:'FALL'};
const CN_STUDIO_RX=/bilibili|tencent|haoliners|sparkly key|colored pencil|original force|wawayu|buildup|foch|motion magic|ruo hong|shenman|xuanshi|iqiyi|youku|b\.cmay|cg year|year young|big firebird|nice boat|wonder cat|qing xiang|pb animation|l²|xing yi kai chen|studio lan|tencent penguin|china literature|yuewen|mihoyo/i;
function malStatus(x){const k=String(x||'').toLowerCase().replace(/\s+/g,'_');return k.includes('currently')?'RELEASING':k.includes('not_yet')?'NOT_YET_RELEASED':'FINISHED';}
function isChineseMal(x){
  const names=[...(x.studios||[]),...(x.producers||[]),...(x.licensors||[])].map(z=>z&&z.name||'').join(' ');
  if(CN_STUDIO_RX.test(names))return true;
  const jp=String(x.title_japanese||'');
  return /[\u4e00-\u9fff]/.test(jp)&&!/[\u3040-\u30ff]/.test(jp)&&/\b(ONA|TV)\b/i.test(String(x.type||''))&&/(chinese|donghua|china)/i.test(String(x.title||'')+' '+(x.title_synonyms||[]).join(' ')+' '+names)
    || /[\u4e00-\u9fff]{2,}/.test(jp)&&!/[\u3040-\u30ff]/.test(jp)&&String(x.type||'').toUpperCase()==='ONA';
}
const BC_DAYS={sunday:0,monday:1,tuesday:2,wednesday:3,thursday:4,friday:5,saturday:6};
const BC_ES=['domingos','lunes','martes','miércoles','jueves','viernes','sábados'];
function malBroadcast(b){
 if(!b)return null;let day=b.day,time=b.time;
 if((!day||!time)&&b.string){const mm=/(\w+?)s?\s+at\s+(\d{1,2}:\d{2})/i.exec(b.string);if(mm){day=mm[1];time=mm[2];}}
 if(!day||!time)return null;const di=BC_DAYS[String(day).toLowerCase().replace(/s$/,'')];if(di==null)return null;
 const [hh,mi]=String(time).split(':').map(Number);if(isNaN(hh)||isNaN(mi))return null;
 return {di,hh,mi};
}
function nextBroadcast(bc){
 const J=9*3600e3,nowJ=new Date(Date.now()+J);
 let t=Date.UTC(nowJ.getUTCFullYear(),nowJ.getUTCMonth(),nowJ.getUTCDate()+((bc.di-nowJ.getUTCDay()+7)%7),bc.hh,bc.mi)-J;
 if(t<=Date.now())t+=7*864e5;
 return Math.floor(t/1000);
}
function malMap(x){
 const aired=x.aired||{},from=aired.from?new Date(aired.from):null;
 const title={romaji:x.title||'',english:x.title_english||'',native:x.title_japanese||''};
 const img=x.images&&x.images.jpg||{};
 return {id:x.mal_id,title,coverImage:{large:img.large_image_url||img.image_url||''},format:String(x.type||'').toUpperCase().replace(/\s+/g,'_'),episodes:x.episodes||null,status:malStatus(x.status),countryOfOrigin:isChineseMal(x)?'CN':'JP',averageScore:x.score?Math.round(x.score*10):null,season:x.season?MAL_SEASON[String(x.season).toLowerCase()]||String(x.season).toUpperCase():null,seasonYear:x.year||(from&&from.getFullYear())||null,nextAiringEpisode:null,bannerImage:null,description:x.synopsis||'',genres:(x.genres||[]).map(g=>g.name||g),duration:parseInt(x.duration)||null,siteUrl:x.url||(MAL_WEB+'/anime/'+x.mal_id),startDate:{year:from&&from.getFullYear()||null,month:from&&from.getMonth()+1||null,day:from&&from.getDate()||null},studios:{nodes:(x.studios||[]).map(z=>({name:z.name||z}))},externalLinks:(x.external||[]).map(z=>({site:z.name,url:z.url,type:'OTHER',language:null})),streamingEpisodes:[],trailer:x.trailer&&x.trailer.youtube_id?{id:x.trailer.youtube_id,site:'youtube'}:null,synonyms:x.title_synonyms||[],broadcast:malBroadcast(x.broadcast),sourceMal:true};
}
function withTimeout(p,ms,msg){let t;return Promise.race([p,new Promise((_,rej)=>{t=setTimeout(()=>rej(new Error(msg)),ms);})]).finally(()=>clearTimeout(t));}
const JK={last:0,chain:Promise.resolve(),downUntil:0};
function jikanSlot(){const p=JK.chain.then(async()=>{const w=JK.last+500-Date.now();if(w>0)await sleep(w);JK.last=Date.now();});JK.chain=p.catch(()=>{});return p;}
async function jikanGet(path){
  if(Date.now()<JK.downUntil)throw new Error('Jikan en pausa (no respondía)');
  for(let a=0;a<3;a++){
    await jikanSlot();
    let r;
    try{r=await withTimeout(Z.call('web.get',{url:MAL_API+path}),15000,'Jikan no respondió en 15 s');}
    catch(e){JK.downUntil=Date.now()+5*60e3;animeHealth('MyAnimeList · Jikan (API)',false,String(e.message||e));throw e;}
    if(r.status===429||r.status>=500){await sleep(1500*(a+1));continue;}
    if(r.status<200||r.status>=400){const m='Jikan respondió '+r.status;animeHealth('MyAnimeList · Jikan (API)',false,m);throw new Error(m);}
    try{const j=JSON.parse(r.body);animeHealth('MyAnimeList · Jikan (API)',true);return j;}catch{throw new Error('Jikan devolvió datos inválidos');}
  }
  JK.downUntil=Date.now()+2*60e3;animeHealth('MyAnimeList · Jikan (API)',false,'Saturado (429/5xx)');throw new Error('Jikan saturado');
}
const malGet=jikanGet;
async function malWebDoc(url){
  const r=await withTimeout(Z.call('web.safeGet',{url,origin:MAL_WEB+'/'}),20000,'MyAnimeList no respondió en 20 s');
  if(!r||r.status<200||r.status>=400){const m='MyAnimeList respondió '+(r&&r.status);animeHealth('MyAnimeList · web',false,m);throw new Error(m);}
  animeHealth('MyAnimeList · web',true);
  return {doc:new DOMParser().parseFromString(r.body||'','text/html'),url:r.url||url};
}
function malImg(n,base){if(!n)return '';const u=n.getAttribute('data-src')||(n.getAttribute('data-srcset')||'').split(/\s+/)[0]||n.getAttribute('src')||'';if(!u||u.startsWith('data:'))return '';return absUrl(u,base).replace(/\/r\/\d+x\d+\//,'/').replace(/\?.*$/,'');}
function malParseList(doc,base){
  const out=new Map();
  for(const a of doc.querySelectorAll('a[href]')){
    const href=absUrl(a.getAttribute('href'),base),m=/^https:\/\/myanimelist\.net\/anime\/(\d+)(?:\/[^\/?#]+)?\/?$/.exec(href||'');if(!m)continue;
    const id=+m[1],row=a.closest('tr,.seasonal-anime,.js-seasonal-anime,article,li,.list,.information')||a.parentElement;
    const x=out.get(id)||{mal_id:id,title:'',images:{jpg:{}},type:'',episodes:null,score:null,status:'',url:MAL_WEB+'/anime/'+id,aired:{}};
    const t=cleanTitle(a.textContent||'');if(t&&t.length>1&&t.length<180&&(!x.title||a.matches('.hoverinfo_trigger strong, .link-title, h3 a, h2 a, strong a')||t.length>x.title.length&&!x.title))x.title=x.title&&!a.closest('h2,h3')?x.title:t;
    if(!x.title&&t)x.title=t;
    if(row){
      if(!x.images.jpg.image_url){const u=malImg(row.querySelector('img'),base);if(u)x.images.jpg.image_url=u;}
      const info=row.textContent.replace(/\s+/g,' ');
      if(x.episodes==null){const ep=/\((\d+)\s*eps?\)/i.exec(info)||/\b(\d+)\s*eps?\b/i.exec(info);if(ep)x.episodes=+ep[1];}
      if(!x.type){const ty=/\b(TV Special|TV|Movie|OVA|ONA|Special|Music)\b/.exec(info);if(ty)x.type=ty[1];}
      if(x.score==null){const sc=row.querySelector('.score-label,.js-score,.score');const v=sc&&parseFloat(sc.textContent);if(v>0&&v<=10)x.score=v;}
      if(!x.aired.from){const y=/\b(19[6-9]\d|20[0-4]\d)\b/.exec(info);if(y)x.aired.from=y[1]+'-01-01';}
    }
    out.set(id,x);
  }
  return [...out.values()].filter(x=>x.title&&!/^(add to list|edit|more|watch)/i.test(x.title));
}
async function malWebDetail(id){
  const {doc,url}=await malWebDoc(MAL_WEB+'/anime/'+id);
  const side={};
  for(const sp of doc.querySelectorAll('span.dark_text')){const k=sp.textContent.replace(':','').trim(),box=sp.parentElement;if(!box)continue;const v=box.textContent.replace(sp.textContent,'').replace(/\s+/g,' ').trim();side[k]={v,links:[...box.querySelectorAll('a')].map(x=>x.textContent.trim()).filter(Boolean)};}
  const og=p=>{const m=doc.querySelector('meta[property="'+p+'"]');return m?m.getAttribute('content'):'';};
  const title=cleanTitle(firstText(doc,['h1.title-name','h1 strong','h1'])||og('og:title'));
  const pr=side.Premiered&&/(\w+)\s+(\d{4})/.exec(side.Premiered.v);const air=side.Aired&&/(\d{4})/.exec(side.Aired.v);
  const x={mal_id:+id,url,title,title_english:side.English?side.English.v:'',title_japanese:side.Japanese?side.Japanese.v:'',title_synonyms:side.Synonyms?side.Synonyms.v.split(',').map(z=>z.trim()).filter(Boolean):[],
    images:{jpg:{large_image_url:og('og:image')||malImg(doc.querySelector('img[itemprop="image"]'),url)}},type:side.Type?(side.Type.links[0]||side.Type.v):'',episodes:side.Episodes&&parseInt(side.Episodes.v)||null,
    status:side.Status?side.Status.v:'',score:parseFloat((doc.querySelector('.score-label')||{}).textContent)||null,season:pr?pr[1]:null,year:pr?+pr[2]:null,aired:{from:air?air[1]+'-01-01':null},
    synopsis:(firstText(doc,['p[itemprop="description"]'])||og('og:description')||'').trim(),genres:(side.Genres||side.Genre||{links:[]}).links.map(n=>({name:n})),duration:side.Duration?side.Duration.v:'',
    broadcast:side.Broadcast?{string:side.Broadcast.v}:null,
    studios:(side.Studios||{links:[]}).links.map(n=>({name:n})),producers:(side.Producers||{links:[]}).links.map(n=>({name:n})),external:[]};
  return malMap(x);
}
/* Donghua: Jikan no filtra por país. Se buscan en tiempo real los ID de estudios chinos en MAL y se filtra por ellos. */
const CN_STUDIO_NAMES=['bilibili','Tencent Penguin Pictures','Haoliners Animation League','Sparkly Key Animation Studio','Colored Pencil Animation','Original Force','Wawayu Animation','BUILDUP Entertainment','Foch Films','Motion Magic','Ruo Hong Culture','Shenman Culture','iQIYI','Youku','B.CMAY PICTURES','CG Year'];
async function cnProducerIds(){
  if(Array.isArray(S.cnProducers)&&S.cnProducers.length&&Date.now()-(S.cnProducersAt||0)<30*864e5)return S.cnProducers;
  const ids=new Set();
  for(const n of CN_STUDIO_NAMES){try{const j=await jikanGet('/producers?q='+encodeURIComponent(n)+'&limit=3');for(const p of j.data||[]){const nm=(p.titles||[]).map(t=>t.title).join(' ')||p.name||'';if(normTxt(nm).includes(normTxt(n).split(' ')[0]))ids.add(p.mal_id);}}catch(e){if(Date.now()<JK.downUntil)break;}}
  if(ids.size){S.cnProducers=[...ids];S.cnProducersAt=Date.now();save();}
  return [...ids];
}
/* ═══ V73 · Catálogo desde los sitios de anime/donghua ═══
   Consulta segura (sin WebView ni scripts). Crunchyroll no se incluye: su web se genera con JavaScript
   y no entrega el catálogo en HTML; sigue disponible en la búsqueda de coincidencias de cada ficha. */
const JK_RESERVED=/^(buscar|directorio|horario|top|genero|generos|letra|tipo|ranking|login|registro|perfil|lista|listas|ajax|cdn|cdn-cgi|assets|img|dash|usuario|wp-content|terminos|dmca|contacto|guardados|emision|ova|ona|peliculas?|especiales|calendario|politica|privacidad|ayuda)$/i;
/* V75/V144 · Cada sitio prueba varias direcciones de directorio y se queda con la que dé series.
   AnimeFLV (animeflv.or.at) usa WordPress: /?s= para búsqueda y /anime/ para directorio (/browse da 404). */
const PROV_CATALOG={
 /* V97/V144 · Crunchyroll participa en el catálogo con WebView2 (prioriza /es/ para títulos y fichas en español). */
 zdef12:{browse:['https://www.crunchyroll.com/es/videos/new','https://www.crunchyroll.com/es/videos/popular','https://www.crunchyroll.com/videos/new'], render:true, strict:false, scope:'a[href*="/series/"], [data-t*="series-card"] a[href*="/series/"], [class*="card"] a[href*="/series/"]',
   series:p=>/^\/(?:[a-z]{2}(?:-[a-z]{2})?\/)?series\/[A-Z0-9]+(?:\/[^/?#]+)?\/?$/i.test(p)},
 zdef07:{browse:['https://tioanime.com/directorio','https://tioanime.com/directorio?p=1'], strict:false, scope:'article.anime, ul.animes article, .animes li, a[href*="/anime/"]',
   series:p=>/^\/anime\/[a-z0-9][a-z0-9-]{1,}\/?$/i.test(p), episode:p=>/^\/ver\/[a-z0-9][a-z0-9-]*-\d+(?:\.\d+)?\/?$/i.test(p)},
 zdef08:{browse:['https://jkanime.net/directorio','https://jkanime.net/directorio?p=1'], strict:true, scope:'.anime__item, .card, .anime_item, .listado article, .row .col article, [class*="custom_item"]', script:true,
   series:p=>{const s=p.split('/').filter(Boolean);return s.length===1&&/^[a-z0-9][a-z0-9-]{2,}$/i.test(s[0])&&!JK_RESERVED.test(s[0]);}},
 zdef09:{browse:['https://animeflv.or.at/anime/','https://animeflv.or.at/','https://animeflv.or.at/directorio','https://animeflv.or.at/lista-de-anime'], strict:false, scope:'ul.ListAnimes li, .ListAnimes li, article.Anime, .Anime, .anime, .animes article, [class*="anime"], article, main',
   series:p=>/^\/(?:anime|animes|serie|series)\/[^/?#]{2,}\/?$/i.test(p)&&!/^\/(?:anime|animes|serie|series)\/?$/i.test(p)},
 zdef10:{browse:['https://tiodonghua.lat/'], series:p=>/^\/donghua\/[^/]+$/i.test(p)},
 zdef11:{browse:['https://www.mundodonghua.com/lista-donghuas'], series:p=>/^\/donghua\/[^/]+$/i.test(p)}
};
const BADGE_WORDS=/^(serie|series|ona|ova|oad|tv|pel[ií]cula|movie|especial|special|en emisi[oó]n|emisi[oó]n|en espera|concluido|finalizado|terminado|pr[oó]ximamente|estreno|nuevo|latino|castellano|sub|subtitulado|doblado|hd|\d+\s*eps?\.?)$/i;
const PROMO_RX=/(nos falta|te falta|pide (tu|un)|p[ií]delo|solicita|request|sugiere|donar|donaci[oó]n|[uú]nete|discord|publicidad|anuncio|app oficial|descarga la app)/i;
/* V74 · Filtros contra basura de la interfaz (menús, botones, géneros, logos) */
const UI_WORDS=/^(inicio|home|directorio|emisi[oó]n|en emisi[oó]n|horario|calendario|login|iniciar sesi[oó]n|registr(o|arse)|mi lista|mis listas|perfil|favoritos|ver todo|ver todos|ver m[aá]s|m[aá]s|siguiente|anterior|buscar|filtrar|generos?|g[eé]neros?|tipo|estado|a[nñ]o|temporada|orden(ar)?|top|ranking|populares?|recientes?|nuevos?|[uú]ltimos?|episodios?|cap[ií]tulos?|animes?|peliculas?|pel[ií]culas?|ovas?|onas?|especiales?|tv|donar|discord|facebook|twitter|telegram|contacto|dmca|t[eé]rminos|privacidad|ayuda|faq|menu|men[uú]|cerrar|abrir|play|reproducir|descargar|compartir|seguir)$/i;
const GENRES=/^(acci[oó]n|aventura|comedia|drama|ecchi|fantas[ií]a|harem|isekai|magia|mecha|misterio|m[uú]sica|psicol[oó]gico|romance|escolares?|ciencia ficci[oó]n|seinen|shoujo|shounen|shojo|shonen|slice of life|deportes?|sobrenatural|suspenso|terror|vampiros?|artes marciales|militar|parodia|polic[ií]a|demonios|juegos|hist[oó]rico|samurai|superpoderes|espacial|josei|yaoi|yuri|kids|infantil|latino|castellano|subtitulado)$/i;
function goodCatalogTitle(t){
  t=(t||'').trim();
  if(t.length<3||t.length>140)return false;
  if(UI_WORDS.test(t)||GENRES.test(t)||BADGE_WORDS.test(t)||PROMO_RX.test(t))return false;
  if(/^[\d\s.:\-/·|]+$/.test(t))return false;                 // solo números o fechas
  if(/^(episodio|cap[ií]tulo|ep\.?)\s*\d+/i.test(t))return false; // enlaces a episodios
  if(/^(ver|leer)\s+(ahora|online|anime)/i.test(t))return false;
  return true;
}
function bestTitle(a,box,img){
  const cands=[a.getAttribute('title'),img&&img.getAttribute('alt'),
    ...[...box.querySelectorAll('h1,h2,h3,h4,h5,.title,[class*="title"],[class*="name"],strong,b')].map(n=>n.textContent),
    a.textContent];
  for(const c of cands){const t=cleanTitle(c||'');if(goodCatalogTitle(t))return t;}
  // último recurso: quitar del texto las etiquetas de estado
  const t=cleanTitle((a.textContent||'').replace(/\b(Serie|ONA|OVA|TV|Pel[ií]cula|En emisi[oó]n|En espera|Concluido|Finalizado)\b/gi,' '));
  return goodCatalogTitle(t)?t:'';
}
/* JKAnime y otros: datos de series dentro de <script> (solo se LEEN como texto, nunca se ejecutan) */
function seriesFromScripts(scripts,rule,cfg){
  const out=[];const seen=new Set();const home=rule.home.replace(/\/$/,'');
  for(const code of scripts||[]){
    const rx=/\{[^{}]{0,1500}?"slug"\s*:\s*"([^"]{2,120})"[^{}]{0,1500}?\}/g;let m;
    while((m=rx.exec(code))){
      let o=null;try{o=JSON.parse(m[0]);}catch{try{o=JSON.parse(m[0].replace(/\\\//g,'/'));}catch{}}
      const get=(k)=>{if(o&&o[k]!=null)return String(o[k]);const mm=new RegExp('"'+k+'"\\s*:\\s*"((?:[^"\\\\]|\\\\.)*)"').exec(m[0]);return mm?mm[1].replace(/\\\//g,'/').replace(/\\u([0-9a-f]{4})/gi,(_,h)=>String.fromCharCode(parseInt(h,16))):'';};
      const slug=get('slug').replace(/^\/+|\/+$/g,'');if(!slug||seen.has(slug))continue;
      const title=cleanTitle(get('title')||get('name')||get('nombre')||get('titulo'));
      const cover=get('image')||get('thumbnail')||get('cover')||get('poster')||get('img')||get('imagen');
      const url=home+'/'+slug+'/';let p;try{p=new URL(url).pathname.replace(/\/+$/,'');}catch{continue}
      if(!cfg.series(p)||!goodCatalogTitle(title))continue;
      seen.add(slug);out.push({url,title,cover:cover?absUrl(cover,rule.home):''});
    }
  }
  return out;
}
function parseCatalogDoc(body,base,rule,cfg){
  const doc=new DOMParser().parseFromString(body||'','text/html'),out=new Map();
  const host=new URL(rule.home).hostname.replace(/^www\./,'');
  doc.querySelectorAll('header,nav,footer,aside,form,[role="navigation"],[class*="menu"],[class*="navbar"],[class*="sidebar"],[class*="footer"],[class*="pagination"],[class*="breadcrumb"],[class*="filter"]').forEach(n=>n.remove());
  let anchors=[];
  if(cfg.scope){for(const bx of doc.querySelectorAll(cfg.scope))anchors.push(...bx.querySelectorAll('a[href]'));}
  if(!anchors.length)anchors=[...doc.querySelectorAll('a[href]')];
  for(const a of anchors){
    const u=absUrl(a.getAttribute('href'),base);let p;
    try{const x=new URL(u);if(x.hostname.replace(/^www\./,'')!==host)continue;p=x.pathname.replace(/\/+$/,'');}catch{continue}
    if(!cfg.series(p))continue;
    const box=a.closest('article,li,[class*="item"],[class*="card"],[class*="anime"]')||a;
    if(PROMO_RX.test((box.textContent||'').slice(0,300)))continue;
    const img=a.querySelector('img')||box.querySelector('img');
    let cover=img?absUrl(imgSrc(img),base):'';
    if(!cover){const bgEl=[box,...box.querySelectorAll('[data-setbg],[data-bg],[style*="url("]')].find(n=>bgSrc(n));if(bgEl)cover=absUrl(bgSrc(bgEl),base);}
    if(cover&&(cover.startsWith('data:')||BAD_IMG.test(cover)))cover='';
    const title=bestTitle(a,box,img);
    const key=u.replace(/[?#].*$/,'').replace(/\/+$/,''),prev=out.get(key);
    if(prev){if(!prev.cover&&cover)prev.cover=cover;if(!prev.title&&title)prev.title=title;continue;}
    out.set(key,{url:u,title,cover});
  }
  return [...out.values()].filter(x=>x.title&&(!cfg.strict||x.cover));
}
async function provCatalog(id,q){
  const rule=PROVIDER_RULES[id],cfg=PROV_CATALOG[id];
  const extra=q?(id==='zdef12'?[rule.search(q),'https://www.crunchyroll.com/search?q='+encodeURIComponent(q)]:id==='zdef07'?['https://tioanime.com/directorio?q='+encodeURIComponent(q)]:id==='zdef08'?['https://jkanime.net/buscar/'+encodeURIComponent(q)+'/','https://jkanime.net/directorio?q='+encodeURIComponent(q)]:id==='zdef09'?['https://animeflv.or.at/?s='+encodeURIComponent(q),'https://animeflv.or.at/anime/?s='+encodeURIComponent(q)]:[]):[];
  const urls=[...new Set(q?[rule.search(q),...extra]:cfg.browse)];
  let best=[],lastErr=null;
  for(const url of urls){
    try{
      let r;
      if(cfg.render||rule.render){
        r=await withTimeout(Z.call('web.render',{url,wait:id==='zdef12'?12000:9000}),45000,rule.name+' no respondió al renderizar');
        r={status:200,url:(r&&r.url)||url,body:(r&&r.body)||''};
      }else{
        r=await withTimeout(Z.call('web.safeGet',{url,origin:rule.home}),20000,rule.name+' no respondió en 20 s');
      }
      if(!r||r.status<200||r.status>=400){lastErr=new Error(rule.name+' respondió '+(r&&r.status)+' en '+new URL(url).pathname);continue;}
      let list=parseCatalogDoc(r.body,r.url||url,rule,cfg);
      if(cfg.script){const fromJs=seriesFromScripts(r.scripts,rule,cfg);if(fromJs.length>list.length)list=fromJs;}
      /* AnimeFLV: si cambió las clases CSS, el segundo pase global conserva enlaces de fichas válidos. */
      if(id==='zdef09'&&!list.length){const loose={...cfg,scope:'',strict:false};list=parseCatalogDoc(r.body,r.url||url,rule,loose);}
      if(list.length>best.length)best=list;
      if(best.length>=12)break;
    }catch(e){lastErr=e;}
  }
  if(!best.length){const m=lastErr?String(lastErr.message||lastErr):rule.name+': no se reconocieron series en la página';animeHealth(rule.name,false,m);throw new Error(m);}
  animeHealth(rule.name,true,best.length+' series');
  return best.map(x=>({site:rule.name,url:x.url,title:x.title,cover:x.cover?wimg(x.cover,rule.home):''}));
}
/* V75 · Diagnóstico: guarda lo que recibe la Biblioteca de cada sitio (HTML crudo, limpio y scripts) */
async function saveCatalogDiagnostics(){
  const ids=Object.keys(PROV_CATALOG);let n=0,dir='';
  for(const id of ids){
    const rule=PROVIDER_RULES[id],cfg=PROV_CATALOG[id],slug=rule.name.replace(/\W+/g,'');
    for(const [i,url] of cfg.browse.entries()){
      let r;try{r=await Z.call('web.safeGet',{url,origin:rule.home,diag:true});}catch(e){r={status:'ERROR',url,body:String(e.message||e),raw:'',scripts:[]};}
      const found=r&&r.body?parseCatalogDoc(r.body,r.url||url,rule,cfg):[];
      const js=cfg.script?seriesFromScripts(r&&r.scripts,rule,cfg):[];
      const info=`URL pedida: ${url}\nURL final: ${r&&r.url}\nEstado: ${r&&r.status}\nTamaño crudo: ${(r&&r.raw||'').length}\nTamaño limpio: ${(r&&r.body||'').length}\nScripts en línea: ${(r&&r.scripts||[]).length}\nSeries reconocidas (HTML): ${found.length}\nSeries reconocidas (scripts): ${js.length}\n\n`+found.concat(js).slice(0,60).map(x=>x.title+' | '+x.url+' | '+(x.cover||'(sin portada)')).join('\n');
      dir=await Z.call('diag.save',{name:`${slug}_${i}_resumen.txt`,text:info});
      await Z.call('diag.save',{name:`${slug}_${i}_crudo.html`,text:(r&&r.raw)||''});
      await Z.call('diag.save',{name:`${slug}_${i}_scripts.txt`,text:((r&&r.scripts)||[]).join('\n\n/* ───── */\n\n')});
      n++;
    }
  }
  await Z.call('diag.save',{name:'LEEME.txt',text:'Diagnóstico Zhaitos · '+new Date().toLocaleString('es')+'\nComprime esta carpeta en un ZIP y súbela al chat de soporte.\n',open:true});
  return {n,dir};
}
async function provBrowse(kind,q){
  const ids=Object.keys(PROV_CATALOG).filter(id=>PROVIDER_RULES[id].kind===kind);
  const res=await Promise.allSettled(ids.map(id=>provCatalog(id,q)));
  const merged=new Map(),errs=[];
  res.forEach((r,i)=>{
    const name=PROVIDER_RULES[ids[i]].name;
    if(r.status!=='fulfilled'){const m=String(r.reason&&r.reason.message||r.reason);errs.push(name+': '+m);animeHealth(name,false,m);return;}
    let rows=r.value;if(q){rows=rows.filter(x=>matchesQuery(x.title,q));}
    for(const x of rows){
      const k=normTxt(x.title);if(!k||k.length<3)continue;const m=merged.get(k);
      if(m){if(!m.sites.some(s=>s.site===x.site))m.sites.push({site:x.site,url:x.url});if(!m.cover&&x.cover)m.cover=x.cover;}
      else merged.set(k,{_prov:true,id:'prov:'+k,kind,title:x.title,cover:x.cover,sites:[{site:x.site,url:x.url}]});
    }
  });
  const list=[...merged.values()];
  if(!list.length)throw new Error(errs.length?errs.join(' · '):'Los sitios no devolvieron series');
  list.sort((a,b)=>b.sites.length-a.sites.length);
  return list.slice(0,90);
}
const SHORT={TioAnime:'TIO',JKAnime:'JK',AnimeFLV:'FLV',TioDonghua:'TIOD',MundoDonghua:'MUNDO'};
async function annotateAvailability(pairs,isAlive){
 const queue=[];
 for(const [m,el] of pairs){
  const rules=Object.values(PROVIDER_RULES).filter(r=>r.kind===kindOf(m)&&!r.render);
  const bar=h('div',{class:'avail'},rules.map(r=>h('span',{class:'chip wait','data-site':r.name,text:(SHORT[r.name]||r.name)+' …'})));
  el.append(bar);
  for(const r of rules)queue.push({m,r,bar});
 }
 let i=0;
 const worker=async()=>{while(i<queue.length&&isAlive()){const {m,r,bar}=queue[i++];let res;try{res=adjustUpcoming({...await providerMatch(r,m)},m);}catch{res={available:false}}
  const c=bar.querySelector('[data-site="'+r.name+'"]');if(!c)continue;
  c.className='chip '+(res.available?'ok':'no');c.textContent=(SHORT[r.name]||r.name)+(res.available?' ✓':' ✕');
  c.title=res.available?availText(res):'No encontrado'+(res.note?' · '+res.note:'');}};
 await Promise.all([worker(),worker(),worker()]);
}
function provCard(x){return card({cover:x.cover,title:x.title,sub:x.sites.map(s=>s.site).join(' · '),onclick:()=>openProvAnime(x)});}
function anyCard(m){return m&&m._prov?provCard(m):alCard(m);}
function openProvAnime(x){
  const body=showDetail((x.kind==='donghua'?'DONGHUA':'ANIME')+' · '+x.sites.map(s=>s.site).join(' / '));
  const m={id:x.id,title:{romaji:x.title,english:'',native:''},synonyms:[],countryOfOrigin:x.kind==='donghua'?'CN':'JP',format:'',status:'',seasonYear:null,startDate:{}};
  const findMal=async()=>{
    toast('Buscando la ficha en MyAnimeList...');
    try{const r=await al(Q_BROWSE,{page:1,search:x.title,country:m.countryOfOrigin,sort:['POPULARITY_DESC']});
      const f=(r.Page.media||[]).filter(z=>!z._prov).sort((a,b)=>scoreCandidate(alTitle(b),m)-scoreCandidate(alTitle(a),m))[0];
      if(f)openAnime(f.id);else toast('MyAnimeList no está disponible o no tiene esta serie');}
    catch(e){toast('MyAnimeList no respondió');}
  };
  body.append(h('div',{style:'display:flex;gap:24px;padding:16px;flex-wrap:wrap;align-items:flex-start'},
    h('div',{style:'width:220px;flex:none'},
      x.cover?h('img',{src:x.cover,alt:'',style:'width:100%;border-radius:6px;display:block'}):h('div',{class:'nocv',style:'height:300px',text:initials(x.title)}),
      (()=>{
        const webKey='web:'+String(x.kind||'anime')+':'+String(x.id||x.title).toLowerCase().replace(/[^a-z0-9]+/g,'-');
        const watch=btn('',()=>{
          let e=S.anime[webKey];
          if(!e){e=S.anime[webKey]={id:webKey,title:x.title,cover:x.cover||'',kind:x.kind||'anime',progress:0,addedAt:Date.now(),my:'watching'};}
          else e.my=e.my==='watching'?'paused':'watching';
          e.title=x.title;e.cover=x.cover||e.cover||'';e.kind=x.kind||e.kind||'anime';e.updatedAt=Date.now();save();paint();
        },'primary');
        function paint(){watch.textContent=S.anime[webKey]&&S.anime[webKey].my==='watching'?'✓ VIENDO AHORA':'▶ ESTOY VIENDO';}
        paint(); return h('div',{style:'margin-top:10px'},watch);
      })(),
      h('div',{class:'subhead'},h('span',{text:'ABRIR EN'})),
      x.sites.map(s=>btn(s.site.toUpperCase()+' ↗',()=>openSame(s.url))),
      btn('BUSCAR FICHA EN MYANIMELIST',findMal)),
    h('div',{style:'flex:1;min-width:260px'},
      h('h1',{text:x.title}),
      h('div',{class:'dim',text:'Ficha leída de los sitios porque MyAnimeList no respondió. Puntuación, sinopsis y temporada no están disponibles en este modo.'}),
      providerAvailabilityBox(m))));
}

const CAT_CACHE=new Map();
function catKey(v){return [v.country||'JP',v.search||'',(v.sort&&v.sort[0])||'',v.season||'',v.year||'',v.page||1].join('|');}
async function malBrowse(v){
  const page=v.page||1,q=(v.search||'').trim(),sort=(v.sort&&String(v.sort[0]))||'TRENDING_DESC',cn=v.country==='CN';
  const key=catKey(v),hit=CAT_CACHE.get(key);if(hit&&Date.now()-hit.at<10*60e3)return hit.data;
  let list=null,hasNext=false,lastErr=null;
  // 1) Jikan
  try{
    let path;
    if(cn){
      const ids=await cnProducerIds();
      const ord=sort==='SCORE_DESC'?'order_by=score&sort=desc':sort==='START_DATE_DESC'?'order_by=start_date&sort=desc':'order_by=members&sort=desc';
      path='/anime?'+(q?'q='+encodeURIComponent(q)+'&':'')+(ids.length?'producers='+ids.join(',')+'&':'')+ord+(sort==='TRENDING_DESC'&&!q?'&status=airing':'')+'&page='+page+'&limit=25&sfw=true';
    }else if(q)path='/anime?q='+encodeURIComponent(q)+'&page='+page+'&limit=25&sfw=true&order_by=members&sort=desc';
    else if(v.season&&v.year)path='/seasons/'+v.year+'/'+String(v.season).toLowerCase()+'?page='+page+'&limit=25&sfw=true';
    else if(sort==='POPULARITY_DESC')path='/top/anime?filter=bypopularity&page='+page+'&limit=25&sfw=true';
    else if(sort==='SCORE_DESC')path='/top/anime?page='+page+'&limit=25&sfw=true';
    else if(sort==='START_DATE_DESC')path='/seasons/now?page='+page+'&limit=25&sfw=true';
    else path='/top/anime?filter=airing&page='+page+'&limit=25&sfw=true';
    const j=await jikanGet(path);
    list=(j.data||[]).map(malMap);hasNext=!!(j.pagination&&j.pagination.has_next_page);
    if(cn&&q){const f=list.filter(m=>m.countryOfOrigin==='CN');if(f.length)list=f;}
  }catch(e){lastErr=e;}
  // 2) Plan B: catálogo leído de los propios sitios (TioAnime, JKAnime, AnimeFLV / TioDonghua, MundoDonghua)
  let provErr=null,source='mal';
  if(!list&&page===1){try{list=await provBrowse(cn?'donghua':'anime',q);hasNext=false;source='sitios';}catch(e){provErr=e;}}
  // 3) Plan C: páginas públicas de MyAnimeList
  if(!list){
    try{
      const off=(page-1)*50;let url;
      if(q)url=MAL_WEB+'/anime.php?cat=anime&q='+encodeURIComponent(q.length<3?q+'   ':q)+'&show='+off;
      else if(cn&&Array.isArray(S.cnProducers)&&S.cnProducers.length)url=MAL_WEB+'/anime/producer/'+S.cnProducers[(page-1)%S.cnProducers.length];
      else if(v.season&&v.year)url=MAL_WEB+'/anime/season/'+v.year+'/'+String(v.season).toLowerCase();
      else if(sort==='POPULARITY_DESC')url=MAL_WEB+'/topanime.php?type=bypopularity&limit='+off;
      else if(sort==='SCORE_DESC')url=MAL_WEB+'/topanime.php?limit='+off;
      else if(sort==='START_DATE_DESC')url=MAL_WEB+'/anime/season';
      else url=MAL_WEB+'/topanime.php?type=airing&limit='+off;
      const {doc,url:u}=await malWebDoc(url);
      list=malParseList(doc,u).map(malMap);
      if(cn){const f=list.filter(m=>m.countryOfOrigin==='CN');list=f.length||!q?f:list;}
      hasNext=/topanime|anime\.php/.test(url)&&list.length>=20||cn&&Array.isArray(S.cnProducers)&&page<S.cnProducers.length;
    }catch(e2){
      throw new Error('No se pudo cargar el catálogo. Jikan: '+String(lastErr&&lastErr.message||'—')+' · Sitios: '+String(provErr&&provErr.message||'—')+' · MyAnimeList: '+String(e2.message||e2));
    }
  }
  const data={Page:{pageInfo:{hasNextPage:hasNext},media:list,source}};
  CAT_CACHE.set(key,{at:Date.now(),data});
  if(page===1){S.catCache=S.catCache||{};S.catCache[key]=list.slice(0,25);const ks=Object.keys(S.catCache);if(ks.length>8)delete S.catCache[ks[0]];save();}
  return data;
}
async function al(query, variables) {
 try { return await Z.call('anilist.graphql', { query, variables: variables || {} }); }
 catch (ae) {
  // Jikan queda como respaldo para catálogo/fichas públicas; el calendario sí requiere AniList.
  if(query===Q_MEDIA){
   try{const j=await jikanGet('/anime/'+variables.id+'/full');return {Media:malMap(j.data)};}
   catch(e){try{return {Media:await malWebDetail(variables.id)};}catch(e2){throw ae;}}
  }
  if(query===Q_BROWSE)return malBrowse(variables);
  if(query===Q_IDS){const media=[];for(const id of (variables.ids||[])){if(Date.now()<JK.downUntil)break;try{const j=await jikanGet('/anime/'+id);media.push(malMap(j.data));}catch{}}return {Page:{media}};}
  throw ae;
 }
}

const AL_STATUS = { FINISHED: 'Finalizado', RELEASING: 'En emisión', NOT_YET_RELEASED: 'Próximamente', CANCELLED: 'Cancelado', HIATUS: 'En pausa' };
const FMT = { TV: 'TV', TV_SHORT: 'TV corto', MOVIE: 'Película', SPECIAL: 'Especial', OVA: 'OVA', ONA: 'ONA', MUSIC: 'Música' };
const MY = [['watching', 'VIENDO'], ['planning', 'PENDIENTE'], ['paused', 'EN PAUSA'], ['completed', 'COMPLETADO'], ['dropped', 'ABANDONADO']];
const COUNTRY = { anime: 'JP', donghua: 'CN' };

const alTitle = m => (m.title && (m.title.english || m.title.romaji || m.title.native)) || 'Sin título';
const kindOf = m => (m.countryOfOrigin === 'CN' ? 'donghua' : 'anime');

function aired(e) {
  if (e.next && e.next.episode) return e.next.episode - 1;
  return e.status === 'FINISHED' ? (e.episodes || 0) : null;
}

function syncAnime(e, m) {
  Object.assign(e, {
    title: alTitle(m),
    cover: m.coverImage && m.coverImage.large ? media.img(m.coverImage.large) : e.cover,
    format: m.format, episodes: m.episodes, status: m.status, kind: kindOf(m),
    next: m.nextAiringEpisode ? { episode: m.nextAiringEpisode.episode, airingAt: m.nextAiringEpisode.airingAt } : null
  });
}

function currentSeason() {
  const d = new Date();
  const mo = d.getMonth();
  let year = d.getFullYear();
  let season;
  if (mo === 11) { season = 'WINTER'; year++; }
  else if (mo <= 1) season = 'WINTER';
  else if (mo <= 4) season = 'SPRING';
  else if (mo <= 7) season = 'SUMMER';
  else season = 'FALL';
  return { season, year };
}

/* ═══════════════ Navegación ═══════════════ */
const TABS = [['manga', 'MANGA'], ['anime', 'ANIME'], ['donghua', 'DONGHUA'], ['cal', 'CALENDARIO'], ['settings', 'AJUSTES']];
const SUBS = {
  manga: [['lib', 'BIBLIOTECA'], ['explore', 'EXPLORAR'], ['servers', 'SERVIDORES'], ['local', 'LOCAL']],
  anime: [['lib', 'MI LISTA'], ['explore', 'EXPLORAR'], ['servers', 'SERVIDORES'], ['local', 'LOCAL']],
  donghua: [['lib', 'MI LISTA'], ['explore', 'EXPLORAR'], ['servers', 'SERVIDORES'], ['local', 'LOCAL']]
};
let R = { tab: 'manga', sub: 'lib' };
const lastSub = {};
let RT = 0;
const EX = {};
const LF = {};
/** Ficha abierta ahora mismo (para volver a ella al regresar de uno de tus sitios). */
let LASTD = null;

function go(tab, sub) {
  if (R.tab !== tab) lastSub[R.tab] = R.sub;
  R = { tab, sub: sub || lastSub[tab] || 'lib' };
  render();
}

function render(keepScroll) {
  const tok = ++RT;
  const nav = $('#nav');
  nav.textContent = '';
  for (const [id, label] of TABS) nav.append(h('button', { class: 'tab' + (R.tab === id ? ' on' : ''), text: label, onclick: () => go(id) }));

  renderSitesBar();

  const subs = SUBS[R.tab];
  const sn = $('#subnav');
  sn.textContent = '';
  sn.hidden = !subs;
  if (subs) for (const [id, label] of subs) sn.append(h('button', { class: 'sub' + (R.sub === id ? ' on' : ''), text: label, onclick: () => go(R.tab, id) }));

  const main = $('#main');
  const scroll = keepScroll ? main.scrollTop : 0;
  main.textContent = '';
  let view;
  try {
    switch (R.tab + (subs ? ':' + R.sub : '')) {
      case 'manga:lib': view = viewMangaLib(); break;
      case 'manga:explore': view = viewMangaExplore(tok); break;
      case 'manga:local': view = viewMangaLocal(); break;
      case 'manga:servers': case 'anime:servers': case 'donghua:servers': view = viewServers(R.tab, tok); break;
      case 'anime:lib': case 'donghua:lib': view = viewAnimeList(R.tab); break;
      case 'anime:explore': case 'donghua:explore': view = viewAnimeExplore(R.tab, tok); break;
      case 'anime:local': case 'donghua:local': view = viewVideoLocal(R.tab); break;
      case 'cal': view = viewCalendar(tok); break;
      default: view = viewSettings(); break;
    }
  } catch (e) {
    console.error(e);
    view = errorBox(e, () => render());
  }
  main.append(view);
  main.scrollTop = scroll;
}



/* ═══════════════ Manga: biblioteca ═══════════════ */
function ensureManga(meta) {
  let e = S.manga[meta.key];
  if (!e) e = S.manga[meta.key] = { key: meta.key, src: meta.src, id: meta.id || null, path: meta.path || null, srv: meta.srv || null, read: {}, addedAt: Date.now(), inLib: false };
  if (meta.title) e.title = meta.title;
  if (meta.cover) e.cover = meta.cover;
  if (meta.srv) e.srv = meta.srv;
  // V99 fix: conservar los datos necesarios para volver a abrir obras de conectores web.
  // Antes solo se guardaban los campos de MangaDex/local/servidor, por lo que las obras
  // de VerManhwa, ManhwaWeb, ZonaTMO, OlympusXYZ, MHScans, LeerCapitulo, etc. perdian
  // url/provider al guardarse en la Biblioteca y el clic posterior no podia resolver la fuente.
  if (meta.src === 'web') {
    if (meta.url) e.url = meta.url;
    if (meta.provider) e.provider = meta.provider;
    if (meta.rawCover) e.rawCover = meta.rawCover;
  }
  e.read = e.read || {};
  return e;
}

function mangaCard(e) {
  const sub = e.lastLabel ? 'Leyendo · ' + e.lastLabel : (e.src === 'local' ? 'Archivos locales' : e.src === 'srv' ? 'Servidor propio' : 'MangaDex');
  return card({ cover: e.cover, title: e.title, sub, badge: e.newCount ? '+' + e.newCount : '', onclick: () => openMangaEntry(e) });
}

function openMangaEntry(e) {
  if (e.src === 'md') openMangaDex(e.id);
  else if (e.src === 'web') {
    // Compatibilidad con entradas web guardadas por versiones anteriores que no persistian
    // url/provider: si no se puede reconstruir el conector, abrir la URL si existe y avisar si no.
    if (e.url && e.provider && WEB_SOURCES[e.provider]) ConnectorHub.open(e);
    else if (e.url) openUrl(e.url);
    else toast('Esta entrada web fue guardada sin la dirección de origen. Elimínala de la Biblioteca y agrégala de nuevo desde la búsqueda.', 6000);
  }
  else if (e.src === 'srv') openSrvManga(e);
  else openLocalManga(e.key);
}

function viewMangaLib() {
  const list = Object.values(S.manga).filter(e => e.inLib)
    .sort((a, b) => (b.lastAt || b.addedAt || 0) - (a.lastAt || a.addedAt || 0));
  const filter = h('input', { class: 'inp', type: 'search', placeholder: 'Filtrar biblioteca...' });
  const grid = h('div', { class: 'grid' });
  const fill = () => {
    grid.textContent = '';
    const q = filter.value.trim().toLowerCase();
    for (const e of list) if (!q || (e.title || '').toLowerCase().includes(q)) grid.append(mangaCard(e));
  };
  filter.addEventListener('input', fill);

  applyDetections(false);
  const wrap = h('div', null, detectedBox('manga'), h('div', { class: 'bar' }, filter, h('span', { class: 'grow' }),
    h('span', { class: 'dim', text: list.length + ' series' }), btn('BUSCAR CAPÍTULOS NUEVOS', () => checkUpdates(true))));
  if (!list.length) {
    wrap.append(empty('Tu biblioteca de manga está vacía.',
      btn('EXPLORAR MANGADEX', () => go('manga', 'explore'), 'primary'),
      btn('AÑADIR ARCHIVOS LOCALES', () => go('manga', 'local'))));
  } else {
    wrap.append(grid);
    fill();
  }
  return wrap;
}

function viewMangaExplore(tok) {
  const st = EX.manga || (EX.manga = { q: '', sort: 'followedCount', items: [], offset: 0, total: null });
  const providers = [{ id: 'todos', name: 'TODAS LAS FUENTES', url: '' }, { id: 'mangadex', name: 'MangaDex', url: '' }, ...(S.settings.sites || []).filter(x => x.types.includes('manga'))];
  st.provider = st.provider || 'todos';
  const provider = select(providers.map(x => [x.id, x.name]), st.provider);
  const q = h('input', { class: 'inp wide', type: 'search', placeholder: 'Buscar manga en la fuente seleccionada...', value: st.q });
  const sort = select([
    ['followedCount', 'Más seguidos'], ['latestUploadedChapter', 'Actualizados recientemente'],
    ['rating', 'Mejor valorados'], ['createdAt', 'Nuevos en MangaDex']
  ], st.sort);
  const grid = h('div', { class: 'grid' });
  const status = h('div', { class: 'center dim' });
  const more = btn('CARGAR MÁS', () => load(false));
  more.hidden = true;

  async function load(reset) {
    if (reset) { st.items = []; st.offset = 0; st.total = null; grid.textContent = ''; }
    more.hidden = true;
    status.textContent = 'Cargando...';
    try {
      const r = await mdSearch(st.q, st.sort, st.offset);
      if (tok !== RT) return;
      st.total = r.total;
      st.offset += r.data.length;
      st.items.push(...r.data);
      r.data.forEach(m => grid.append(mdCard(m)));
      status.textContent = st.items.length ? '' : 'Sin resultados en tus idiomas (' + S.settings.langs.join(', ') + ').';
      more.hidden = !r.data.length || st.offset >= st.total;
    } catch (e) {
      if (tok !== RT) return;
      status.textContent = '';
      status.append(errorBox(e, () => load(false)));
    }
  }

  const run = async () => {
    st.q = q.value.trim(); st.sort = sort.value; st.provider = provider.value;
    if (st.provider === 'mangadex') { load(true); return; }
    more.hidden = true; status.textContent = '';
    grid.textContent=''; grid.append(loading(st.provider === 'todos' ? 'BUSCANDO EN TODAS LAS FUENTES...' : 'CARGANDO...'));
    if (st.provider === 'todos') {
      const query = st.q;
      if (!query) { grid.textContent=''; grid.append(empty('Escribe el título que deseas buscar en todas las fuentes.')); return; }
      const enabled = providers.filter(x => x.id !== 'todos' && x.id !== 'mangadex');
      const limit=(p,ms=9000)=>Promise.race([p,new Promise((_,rej)=>setTimeout(()=>rej(new Error('Tiempo agotado')),ms))]);
      const jobs = [
        limit(mdSearch(query, st.sort, 0)).then(r => ({ id:'mangadex', name:'MangaDex', rows:r.data.map(m => ({kind:'md',m})) })),
        ...enabled.map(x => limit(ConnectorHub.search(x.id,query)).then(rows => ({id:x.id,name:x.name,rows:rows.map(e=>({kind:'web',e}))})))
      ];
      const settled = await Promise.allSettled(jobs);
      if (tok !== RT) return;
      grid.textContent='';
      let total=0, ok=0, failed=0;
      const seen=new Set();
      for (const r of settled) {
        if (r.status !== 'fulfilled') { failed++; continue; }
        ok++; const source=r.value;
        for (const item of source.rows) {
          const title=item.kind==='md'?mdTitle(item.m.attributes):item.e.title;
          const key=normTxt(title)+'|'+source.id; if(seen.has(key))continue; seen.add(key); total++;
          if(item.kind==='md') grid.append(mdCard(item.m));
          else { const e=item.e; grid.append(card({cover:e.cover,title:e.title,sub:(e.sub||source.name),onclick:()=>ConnectorHub.open(e)})); }
        }
      }
      status.textContent = total ? `${total} resultados · ${ok} fuentes respondieron${failed ? ` · ${failed} con error` : ''}` : `Sin resultados · ${ok} fuentes respondieron${failed ? ` · ${failed} con error` : ''}`;
      if(!total) grid.append(empty('Ninguna fuente devolvió resultados compatibles para esta búsqueda.'));
      return;
    }
    try { const rows=await ConnectorHub.search(st.provider,st.q); grid.textContent=''; if(!rows.length) grid.append(empty('La fuente no devolvió resultados compatibles.')); else for(const e of rows) grid.append(card({cover:e.cover,title:e.title,sub:e.sub,onclick:()=>ConnectorHub.open(e)})); }
    catch(err){ grid.textContent=''; grid.append(errorBox(err,run)); }
  };
  q.addEventListener('keydown', ev => { if (ev.key === 'Enter') run(); });
  provider.addEventListener('change', () => { st.provider = provider.value; sort.hidden = !['mangadex','todos'].includes(provider.value); q.placeholder = provider.value === 'todos' ? 'Buscar manga/manhwa en todas las fuentes...' : provider.value === 'mangadex' ? 'Buscar manga en MangaDex...' : 'Buscar directamente en ' + provider.options[provider.selectedIndex].text + '...'; });
  sort.addEventListener('change', () => { if (provider.value === 'mangadex') run(); });
  provider.dispatchEvent(new Event('change'));

  if (st.items.length) {
    st.items.forEach(m => grid.append(mdCard(m)));
    more.hidden = st.offset >= st.total;
  } else if (st.provider === 'mangadex') {
    load(true);
  }

  return h('div', null,
    h('div', { class: 'bar' }, provider, q, btn(provider.value === 'todos' ? 'BUSCAR EN TODAS' : 'BUSCAR', run, 'primary'), sort, h('span', { class: 'grow' }),
      h('span', { class: 'dim', text: 'Idiomas: ' + S.settings.langs.join(', ') })),
    grid, status, h('div', { class: 'center' }, more));
}

function mdCard(m) {
  const a = m.attributes;
  const e = S.manga['md:' + m.id];
  return card({
    cover: mdCover(m), title: mdTitle(a),
    sub: [MD_STATUS[a.status], a.year].filter(Boolean).join(' · '),
    mark: e && e.inLib ? '✓' : '',
    onclick: () => openMangaDex(m.id, m)
  });
}

/* ═══════════════ Manga: ficha ═══════════════ */
let DT = 0;

function showDetail(title) {
  LASTD = null;
  const d = $('#detail');
  d.hidden = false;
  d.textContent = '';
  d.scrollTop = 0;
  d.append(h('div', { class: 'dhead' }, btn('← VOLVER', closeDetail), h('span', { class: 't', text: title || '' })));
  const body = h('div');
  d.append(body);
  return body;
}

function closeDetail() {
  LASTD = null;
  ++DT;
  const d = $('#detail');
  d.hidden = true;
  d.textContent = '';
  render(true);
}

async function openMangaDex(id, m, langs) {
  const key = 'md:' + id;
  const body = showDetail('MANGA · MANGADEX');
  LASTD = { t: 'md', id };
  const tok = ++DT;
  body.append(loading());
  try {
    if (!m || !(m.relationships || []).some(r => r.type === 'author')) {
      m = (await mdGet('/manga/' + id, { includes: ['cover_art', 'author', 'artist'] })).data;
    }
    const [chapters, dls] = await Promise.all([
      mdChapters(id, langs || S.settings.langs),
      Z.call('dl.list', { manga: id }).catch(() => ({}))
    ]);
    if (tok !== DT) return;

    for (const [cid, n] of Object.entries(dls || {})) DLS[cid] = { count: n };
    const a = m.attributes;
    const meta = { key, src: 'md', id, title: mdTitle(a), cover: mdCover(m, 512) };
    const e = S.manga[key];
    if (e) {
      e.title = meta.title;
      e.cover = meta.cover;
      if (!langs) e.total = chapters.length;
      e.newCount = 0;
      save();
    }
    const people = (m.relationships || []).filter(r => (r.type === 'author' || r.type === 'artist') && r.attributes)
      .map(r => r.attributes.name);
    const tags = (a.tags || []).map(t => (t.attributes.name || {}).en).filter(Boolean);
    renderMangaDetail(body, meta, {
      desc: mdDesc(a), tags,
      info: [MD_STATUS[a.status], a.year, a.publicationDemographic, [...new Set(people)].join(', ')].filter(Boolean),
      link: 'https://mangadex.org/title/' + id,
      langNote: langs ? 'Mostrando capítulos en: ' + langs.join(', ').toUpperCase() : null,
      retryLang: langs ? null : () => openMangaDex(id, m, ['en']),
      back: langs ? () => openMangaDex(id, m) : null
    }, sortChapters(chapters));
  } catch (err) {
    if (tok !== DT) return;
    body.textContent = '';
    body.append(h('div', { style: 'padding:16px' }, errorBox(err, () => openMangaDex(id, m, langs))));
  }
}

async function openLocalManga(key) {
  const e = S.manga[key];
  if (!e) return;
  const body = showDetail('MANGA · ARCHIVOS LOCALES');
  LASTD = { t: 'local', key };
  const tok = ++DT;
  body.append(loading());
  try {
    const r = await Z.call('local.scanComic', { path: e.path });
    if (tok !== DT) return;
    e.chapters = r.chapters;
    e.cover = localCover(r.chapters) || e.cover;
    save();
  } catch (err) {
    if (tok !== DT) return;
    toast('No se pudo leer: ' + err.message + ' — se muestra la última lista conocida', 5000);
  }
  if (tok !== DT) return;
  const chapters = (e.chapters || []).map(c => ({ id: c.id, t: c.t, title: c.title, type: c.type, pages: c.pages }));
  renderMangaDetail(body, { key, src: 'local', path: e.path, title: e.title, cover: e.cover },
    { desc: e.path, tags: [], info: [chapters.length + ' capítulos', 'Archivos locales'], link: null }, chapters);
}

const localCover = chs => {
  const c = (chs || []).find(x => x.type !== 'pdf' && x.pages > 0);
  return c ? media.page(c.t, 0) : '';
};

function toggleLib(meta) {
  const e = S.manga[meta.key];
  if (e && e.inLib) {
    if (meta.src === 'local') {
      if (!confirm('¿Quitar este manga local de la biblioteca? Tus archivos no se borran.')) return false;
      delete S.manga[meta.key];
    } else {
      e.inLib = false;
    }
  } else {
    const n = ensureManga(meta);
    n.inLib = true;
    n.addedAt = Date.now();
  }
  save();
  return true;
}

function renderMangaDetail(body, meta, info, allChapters) {
  body.textContent = '';
  const isMd = meta.src === 'md';
  let order = [];
  const recompute = () => { order = isMd ? pickChapters(allChapters) : allChapters; };
  recompute();

  const extBtn = isMd ? btn('', () => { S.settings.hideExternal = !S.settings.hideExternal; save(); refresh(); }) : null;
  const verBtn = isMd ? btn('', () => { S.settings.oneVersion = !S.settings.oneVersion; save(); refresh(); }) : null;
  const paintToggles = () => {
    if (!isMd) return;
    const ext = allChapters.filter(c => c.ext).length;
    extBtn.textContent = S.settings.hideExternal ? `SOLO WEB OFICIAL: OCULTOS (${ext})` : `SOLO WEB OFICIAL: VISIBLES (${ext})`;
    extBtn.title = 'Capítulos que MangaDex no aloja y solo se leen en la web oficial (MANGA Plus, etc.)';
    verBtn.textContent = S.settings.oneVersion ? 'VERSIONES: UNA POR CAPÍTULO' : 'VERSIONES: TODAS';
    verBtn.title = 'Con varias traducciones del mismo capítulo, muestra solo la mejor (tu idioma preferido, completa)';
  };
  function refresh() {
    recompute();
    paintToggles();
    paintCont();
    paintList();
  }
  const ent = () => S.manga[meta.key];
  let newestFirst = true;

  const libBtn = btn('', () => {
    if (!toggleLib(meta)) return;
    if (meta.src === 'local' && !ent()) { closeDetail(); return; }
    paintLib();
  });
  const paintLib = () => {
    const inLib = ent() && ent().inLib;
    libBtn.textContent = inLib ? '✓ EN BIBLIOTECA' : '+ AÑADIR A BIBLIOTECA';
    libBtn.classList.toggle('primary', !inLib);
  };

  const contBtn = btn('', () => startReading(), 'primary');
  const lastIndex = () => {
    const l = ent() && ent().last;
    return l ? order.findIndex(c => c.id === l.ch) : -1;
  };
  const paintCont = () => {
    const i = lastIndex();
    const readable = order.some(c => !c.ext);
    contBtn.textContent = !readable ? 'SIN CAPÍTULOS LEGIBLES' : i >= 0 ? '▶ CONTINUAR · ' + chLabel(order[i]) : '▶ EMPEZAR A LEER';
    contBtn.disabled = !readable;
  };
  const ctx = () => ({
    meta, chapters: order,
    pages: meta.src === 'md' ? mdPagesFn(meta.id) : meta.src === 'srv' ? srvPagesFn(meta) : meta.src === 'web' ? webPagesFn : localPagesFn,
    onClose: () => { paintCont(); paintList(); }
  });
  function startReading() {
    let i = lastIndex();
    let page = i >= 0 ? (ent().last.page || 0) : 0;
    if (i < 0) i = order.findIndex(c => !c.ext);
    if (i >= 0) openReader(ctx(), i, page);
  }

  const list = h('div', { class: 'chlist' });
  const count = h('span', { class: 'dim' });
  function paintList() {
    list.textContent = '';
    const read = (ent() && ent().read) || {};
    const cur = ent() && ent().last ? ent().last.ch : null;
    const rows = newestFirst ? [...order].reverse() : order;
    const hidden = allChapters.length - order.length;
    count.textContent = `${order.length} capítulos · ${order.filter(c => read[c.id]).length} leídos` + (hidden ? ` · ${hidden} ocultos` : '');
    if (!order.length) {
      const ext = allChapters.filter(c => c.ext);
      if (!isMd) {
        list.append(h('div', { class: 'loading', text: 'NO SE ENCONTRARON CAPÍTULOS' }));
      } else if (ext.length) {
        list.append(empty(`MangaDex no aloja este manga: sus ${ext.length} capítulos solo se pueden leer en la web oficial (${new URL(ext[0].ext).hostname}).`,
          btn('ABRIR WEB OFICIAL ↗', () => openUrl(ext[ext.length - 1].ext), 'primary'),
          btn('MOSTRAR ESOS CAPÍTULOS', () => { S.settings.hideExternal = false; save(); refresh(); })));
      } else {
        list.append(empty('No hay capítulos en tus idiomas (' + S.settings.langs.join(', ') + ').',
          info.retryLang ? btn('VER CAPÍTULOS EN INGLÉS', info.retryLang, 'primary') : null,
          info.back ? btn('VOLVER A MIS IDIOMAS', info.back) : null,
          btn('CAMBIAR IDIOMAS EN AJUSTES', () => { closeDetail(); go('settings'); })));
      }
      return;
    }
    for (const c of rows) {
      const i = order.indexOf(c);
      const sub = [c.lang && c.lang.toUpperCase(), c.group, c.ext ? 'OFICIAL ↗' : c.type ? (c.type === 'pdf' ? 'PDF' : c.pages + ' págs.') : (c.pages ? c.pages + ' págs.' : ''),
        c.date && new Date(c.date).toLocaleDateString('es')].filter(Boolean).join(' · ');
      const outside = ent() && ent().extLast != null && c.num != null && parseFloat(c.num) <= ent().extLast;
      list.append(h('div', { class: 'ch' + (read[c.id] || outside ? ' read' : '') + (cur === c.id ? ' cur' : '') },
        h('div', { class: 'chl', onclick: () => (c.ext ? openUrl(c.ext) : openReader(ctx(), i, 0)) },
          h('div', { class: 'cht', text: chLabel(c) }), h('div', { class: 'chs', text: sub })),
        meta.src === 'md' && !c.ext ? dlButton(meta.id, c) : null,
        h('button', {
          class: 'icon', title: read[c.id] ? 'Marcar como no leído' : 'Marcar como leído', text: read[c.id] ? '●' : '○',
          onclick: ev => {
            ev.stopPropagation();
            const e = ensureManga(meta);
            if (e.read[c.id]) delete e.read[c.id]; else e.read[c.id] = 1;
            save();
            paintList();
          }
        })));
    }
  }

  const desc = h('div', { class: 'desc', text: info.desc || 'Sin descripción.' });
  const more = h('button', { class: 'more', text: 'VER MÁS', onclick: () => { desc.classList.toggle('open'); more.textContent = desc.classList.contains('open') ? 'VER MENOS' : 'VER MÁS'; } });

  const cover = h('div', { class: 'cv' });
  if (meta.cover) cover.append(h('img', { src: meta.cover, alt: '' })); else cover.append(h('div', { class: 'nocv', text: initials(meta.title) }));

  body.append(h('div', { class: 'dbody' },
    h('div', { class: 'dside' }, cover, contBtn, libBtn,
      info.link ? btn('ABRIR EN ' + (info.sourceName || (meta.src === 'md' ? 'MANGADEX' : 'WEB OFICIAL')) + ' ↗', () => openUrl(info.link)) : null,
      mySitesBox('manga', meta.title, () => S.manga[meta.key], () => ensureManga(meta))),
    h('div', { class: 'dmain' },
      h('h1', { text: meta.title }),
      h('div', { class: 'meta' }, info.info.map(x => h('span', { text: x }))),
      info.tags.length ? h('div', { class: 'tags' }, info.tags.slice(0, 14).map(t => h('span', { class: 'tag', text: t }))) : null,
      desc, more,
      ent() && ent().extLast != null ? h('div', { class: 'next', text: 'Leído en tus sitios hasta el capítulo ' + ent().extLast + ' (los anteriores aparecen atenuados).' }) : null,
      info.langNote ? h('div', { class: 'next' }, h('span', { text: info.langNote + '  ' }), info.back ? btn('VOLVER A MIS IDIOMAS', info.back) : null) : null,
      h('div', { class: 'subhead' }, h('span', { text: 'CAPÍTULOS' }), count, h('span', { class: 'grow' }),
        extBtn, verBtn,
        btn('ORDEN ⇅', () => { newestFirst = !newestFirst; paintList(); }),
        btn('MARCAR TODO LEÍDO', () => {
          const e = ensureManga(meta);
          order.forEach(c => { e.read[c.id] = 1; });
          save();
          paintList();
        })),
      list)));

  paintLib();
  paintToggles();
  paintCont();
  paintList();
  requestAnimationFrame(() => { if (desc.scrollHeight <= desc.clientHeight + 2) more.hidden = true; });
}

/* ── Páginas y descargas ── */
const DLS = {};
const DLB = new Map();

function mdPagesFn(mangaId) {
  return async c => {
    const s = DLS[c.id];
    if (s && s.count) return { urls: Array.from({ length: s.count }, (_, i) => media.dl(mangaId, c.id, i)) };
    return { urls: (await mdRawPages(c.id)).map(media.img) };
  };
}

function localPagesFn(c) {
  if (c.type === 'pdf') return Promise.resolve({ pdf: media.file(c.t) });
  return Promise.resolve({ urls: Array.from({ length: c.pages || 0 }, (_, i) => media.page(c.t, i)) });
}

function paintDlButton(b, s) {
  b.textContent = s.count ? '✓' : s.running ? `${s.done || 0}/${s.total || '?'}` : '⇩';
  b.title = s.count ? 'Descargado · clic para borrar' : s.running ? 'Descargando...' : 'Descargar para leer sin conexión';
  b.classList.toggle('ok', !!s.count);
}

function paintDl(id) {
  const s = DLS[id] || {};
  for (const b of DLB.get(id) || []) {
    if (b.isConnected) paintDlButton(b, s);
    else DLB.get(id).delete(b);
  }
}

function dlButton(mangaId, c) {
  const b = h('button', { class: 'icon' });
  b.addEventListener('click', async ev => {
    ev.stopPropagation();
    const s = DLS[c.id] || {};
    if (s.running) return;
    if (s.count) {
      if (!confirm('¿Borrar la descarga de este capítulo?')) return;
      try { await Z.call('dl.delete', { manga: mangaId, chapter: c.id }); } catch (e) { toast(e.message); return; }
      delete DLS[c.id];
      paintDl(c.id);
      return;
    }
    DLS[c.id] = { running: true, done: 0, total: 0 };
    paintDl(c.id);
    try {
      const urls = await mdRawPages(c.id);
      DLS[c.id].total = urls.length;
      paintDl(c.id);
      await Z.call('dl.chapter', { manga: mangaId, chapter: c.id, urls });
    } catch (e) {
      DLS[c.id] = {};
      paintDl(c.id);
      toast('No se pudo descargar: ' + e.message, 4000);
    }
  });
  if (!DLB.has(c.id)) DLB.set(c.id, new Set());
  DLB.get(c.id).add(b);
  paintDlButton(b, DLS[c.id] || {});
  return b;
}

Z.on('dl', d => {
  const s = DLS[d.chapter] = DLS[d.chapter] || {};
  if (d.error) {
    DLS[d.chapter] = {};
    toast('Descarga fallida: ' + d.error, 4000);
  } else if (d.finished) {
    DLS[d.chapter] = { count: d.total };
    toast('Capítulo descargado');
  } else {
    s.running = true;
    s.done = d.done;
    s.total = d.total;
  }
  paintDl(d.chapter);
});

/* ═══════════════ Manga local ═══════════════ */
function viewMangaLocal() {
  const list = Object.values(S.manga).filter(e => e.src === 'local' && e.inLib)
    .sort((a, b) => (b.lastAt || b.addedAt || 0) - (a.lastAt || a.addedAt || 0));
  const grid = h('div', { class: 'grid' }, list.map(mangaCard));
  return h('div', null,
    h('div', { class: 'bar' },
      btn('+ AÑADIR CARPETA', () => addLocalComic('folder'), 'primary'),
      btn('+ AÑADIR ARCHIVO (CBZ / ZIP / PDF)', () => addLocalComic('file')),
      h('span', { class: 'grow' }),
      h('span', { class: 'dim', text: 'Carpeta: imágenes sueltas, una subcarpeta por capítulo o varios CBZ/ZIP/PDF.' })),
    list.length ? grid : empty('No has añadido manga local todavía.'));
}

async function addLocalComic(kind) {
  try {
    const r = await Z.call('local.addComic', { kind });
    if (!r) return;
    const key = 'lc:' + r.path;
    const e = ensureManga({ key, src: 'local', path: r.path, title: r.title });
    e.inLib = true;
    e.chapters = r.chapters;
    e.cover = localCover(r.chapters);
    save();
    if (!r.chapters.length) toast('No se encontraron imágenes, CBZ/ZIP ni PDF en esa ubicación', 5000);
    else toast(`Añadido: ${r.title} (${r.chapters.length} capítulos)`);
    render(true);
  } catch (err) {
    toast(err.message, 4000);
  }
}

/* ═══════════════ Lector ═══════════════ */
let RD = null;
let barTimer = 0;

function openReader(ctx, idx, page) {
  RD = { ctx, idx, urls: [], pdf: null, page: 0, mode: S.settings.mode, dir: S.settings.dir, fit: S.settings.fit };
  const el = $('#reader');
  el.hidden = false;
  el.textContent = '';

  const top = h('div', { class: 'rbar rtop' },
    btn('✕ CERRAR', closeReader),
    h('div', { class: 'rtitle', id: 'rtitle' }),
    btn('◀ CAP.', () => stepChapter(-1)),
    btn('CAP. ▶', () => stepChapter(1)),
    h('button', { class: 'btn', id: 'rmode', onclick: cycleMode }),
    h('button', { class: 'btn', id: 'rdir', onclick: toggleDir }),
    h('button', { class: 'btn', id: 'rfit', onclick: cycleFit }),
    btn('⛶', toggleFullscreen),
    h('div', { class: 'rpage', id: 'rpage' }));
  const view = h('div', { class: 'rview', id: 'rview', tabindex: '0' });
  const slider = h('input', { type: 'range', min: '0', max: '0', value: '0', id: 'rslider' });
  slider.addEventListener('input', () => goPage(+slider.value));
  el.append(view, top, h('div', { class: 'rbar rbottom' }, slider));

  view.addEventListener('click', onViewClick);
  view.addEventListener('scroll', onViewScroll, { passive: true });
  el.addEventListener('mousemove', showBars);
  paintReaderButtons();
  showBars();
  loadChapter(idx, page || 0);
  view.focus();
}

function closeReader() {
  if (!RD) return;
  if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
  const ctx = RD.ctx;
  RD = null;
  const el = $('#reader');
  el.hidden = true;
  el.textContent = '';
  if (ctx.onClose) ctx.onClose();
}

function showBars() {
  const el = $('#reader');
  el.classList.add('bars');
  clearTimeout(barTimer);
  barTimer = setTimeout(() => el.classList.remove('bars'), 2500);
}

async function loadChapter(idx, page) {
  const ch = RD.ctx.chapters[idx];
  if (!ch) return;
  if (ch.ext) { openUrl(ch.ext); toast('Capítulo oficial: se abre en su web'); return; }
  const r = RD;
  r.idx = idx;
  r.urls = [];
  r.pdf = null;
  $('#rtitle').textContent = `${r.ctx.meta.title}  ·  ${chLabel(ch)}`;
  const view = $('#rview');
  view.textContent = '';
  view.append(h('div', { class: 'rload', text: 'CARGANDO CAPÍTULO...' }));
  try {
    const res = await r.ctx.pages(ch);
    if (RD !== r || r.idx !== idx) return;
    if (res.pdf) r.pdf = res.pdf; else r.urls = res.urls;
    if (!r.pdf && !r.urls.length) throw new Error('El capítulo no tiene páginas');
  } catch (e) {
    if (RD !== r) return;
    view.textContent = '';
    view.append(h('div', { style: 'padding:30vh 20px 0;display:flex;justify-content:center' }, errorBox(e, () => loadChapter(idx, page))));
    return;
  }
  const last = Math.max(0, r.urls.length - 1);
  r.page = page < 0 ? last : Math.min(Math.max(0, page), last);
  renderPages();
  markProgress();
}

function renderPages() {
  const view = $('#rview');
  view.textContent = '';
  view.scrollTop = 0;
  if (RD.pdf) {
    view.append(h('iframe', { class: 'rpdf', src: RD.pdf }));
    updateBar();
    return;
  }
  if (RD.mode === 'vertical') {
    const strip = h('div', { class: 'vstrip fit-' + RD.fit });
    RD.urls.forEach((u, i) => {
      const im = h('img', { src: u, alt: '', draggable: 'false', loading: Math.abs(i - RD.page) <= 2 ? 'eager' : 'lazy', 'data-i': String(i) });
      im.addEventListener('load', () => {
        im.classList.add('ok');
        if (i === RD?.jump) { im.scrollIntoView({ block: 'start' }); RD.jump = null; }
      });
      strip.append(im);
    });
    strip.append(h('div', { class: 'vend', text: 'FIN DEL CAPÍTULO · ESPACIO O CLIC PARA EL SIGUIENTE', onclick: () => stepChapter(1) }));
    view.append(strip);
    RD.jump = RD.page > 0 ? RD.page : null;
    if (RD.page > 0) strip.children[RD.page].scrollIntoView({ block: 'start' });
    updateBar();
    return;
  }
  showPaged();
}

function showPaged() {
  const view = $('#rview');
  view.textContent = '';
  const dbl = RD.mode === 'double';
  const idxs = [RD.page];
  if (dbl && RD.page + 1 < RD.urls.length) idxs.push(RD.page + 1);
  if (RD.dir === 'rtl') idxs.reverse();
  view.append(h('div', { class: 'pages fit-' + RD.fit + (dbl ? ' dbl' : '') },
    idxs.map(i => h('img', { src: RD.urls[i], alt: '', draggable: 'false' }))));
  view.scrollTop = 0;
  for (let i = RD.page + idxs.length; i < Math.min(RD.urls.length, RD.page + idxs.length + 4); i++) {
    const pre = new Image();
    pre.src = RD.urls[i];
  }
  updateBar();
}

function updateBar() {
  if (!RD) return;
  const total = RD.pdf ? 1 : RD.urls.length;
  const slider = $('#rslider');
  slider.max = String(Math.max(0, total - 1));
  slider.value = String(RD.page);
  slider.style.direction = RD.dir === 'rtl' && RD.mode !== 'vertical' ? 'rtl' : 'ltr';
  $('#rpage').textContent = RD.pdf ? 'PDF' : `${RD.page + 1} / ${total}`;
}

function paintReaderButtons() {
  if (!RD) return;
  $('#rmode').textContent = 'MODO: ' + { paged: 'PÁGINA', double: 'DOBLE', vertical: 'VERTICAL' }[RD.mode];
  $('#rdir').textContent = RD.dir === 'rtl' ? 'LECTURA: ← (MANGA)' : 'LECTURA: → (CÓMIC)';
  $('#rfit').textContent = 'AJUSTE: ' + { height: 'PANTALLA', width: 'ANCHO', original: 'ORIGINAL' }[RD.fit];
}

function cycleMode() {
  const modes = ['paged', 'double', 'vertical'];
  RD.mode = S.settings.mode = modes[(modes.indexOf(RD.mode) + 1) % modes.length];
  if (RD.mode === 'double' && RD.page % 2) RD.page--;
  save();
  paintReaderButtons();
  renderPages();
}

function toggleDir() {
  RD.dir = S.settings.dir = RD.dir === 'rtl' ? 'ltr' : 'rtl';
  save();
  paintReaderButtons();
  if (RD.mode !== 'vertical') showPaged();
}

function cycleFit() {
  const fits = ['height', 'width', 'original'];
  RD.fit = S.settings.fit = fits[(fits.indexOf(RD.fit) + 1) % fits.length];
  save();
  paintReaderButtons();
  renderPages();
}

function toggleFullscreen() {
  if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
  else document.documentElement.requestFullscreen().catch(() => {});
}

function goPage(n) {
  if (!RD || RD.pdf) return;
  RD.page = Math.min(Math.max(0, n), RD.urls.length - 1);
  if (RD.mode === 'vertical') {
    const im = $('#rview').querySelectorAll('img')[RD.page];
    if (im) im.scrollIntoView({ block: 'start' });
    updateBar();
  } else {
    showPaged();
  }
  markProgress();
}

function nextPage() {
  if (RD.pdf) return stepChapter(1);
  const step = RD.mode === 'double' ? 2 : 1;
  if (RD.page + step < RD.urls.length) goPage(RD.page + step);
  else stepChapter(1);
}

function prevPage() {
  if (RD.pdf) return stepChapter(-1, true);
  if (RD.page > 0) goPage(RD.page - (RD.mode === 'double' ? 2 : 1));
  else stepChapter(-1, true);
}

function stepChapter(dir, toEnd) {
  if (!RD) return;
  const chs = RD.ctx.chapters;
  const cur = chs[RD.idx];
  let j = RD.idx + dir;
  while (j >= 0 && j < chs.length && (chs[j].ext || (cur.num != null && chs[j].num === cur.num))) j += dir;
  if (j < 0 || j >= chs.length) {
    toast(dir > 0 ? 'No hay más capítulos disponibles' : 'Es el primer capítulo');
    return;
  }
  toast(chLabel(chs[j]), 1500);
  loadChapter(j, dir < 0 && toEnd ? -1 : 0);
}

function onViewClick(ev) {
  if (!RD || RD.pdf) return;
  if (RD.mode === 'vertical') { showBars(); return; }
  const w = ev.currentTarget.clientWidth;
  const x = ev.clientX;
  if (x < w * 0.33) RD.dir === 'rtl' ? nextPage() : prevPage();
  else if (x > w * 0.67) RD.dir === 'rtl' ? prevPage() : nextPage();
  else showBars();
}

let scrollMark = 0;
function onViewScroll() {
  if (!RD || RD.mode !== 'vertical' || RD.pdf) return;
  const v = $('#rview');
  const imgs = v.querySelectorAll('img');
  const line = v.getBoundingClientRect().top + v.clientHeight * 0.3;
  let cur = 0;
  for (let i = 0; i < imgs.length; i++) {
    if (imgs[i].getBoundingClientRect().top <= line) cur = i;
    else break;
  }
  if (v.scrollTop + v.clientHeight >= v.scrollHeight - 8) cur = imgs.length - 1;
  if (cur !== RD.page) {
    RD.page = cur;
    updateBar();
    clearTimeout(scrollMark);
    scrollMark = setTimeout(markProgress, 400);
  }
}

function markProgress() {
  if (!RD) return;
  const ch = RD.ctx.chapters[RD.idx];
  const e = ensureManga(RD.ctx.meta);
  e.last = { ch: ch.id, page: RD.page };
  e.lastLabel = chLabel(ch);
  e.lastAt = Date.now();
  const lastIdx = RD.pdf ? 0 : RD.urls.length - (RD.mode === 'double' ? 2 : 1);
  if (RD.page >= lastIdx) e.read[ch.id] = 1;
  save();
}

function readerKey(ev) {
  if (ev.target && ev.target.tagName === 'INPUT') return;
  const v = $('#rview');
  const vertical = RD.mode === 'vertical';
  const k = ev.key;
  let handled = true;
  if (k === 'Escape') { if (document.fullscreenElement) document.exitFullscreen().catch(() => {}); else closeReader(); }
  else if (k === 'f' || k === 'F' || k === 'F11') toggleFullscreen();
  else if (k === 'm' || k === 'M') cycleMode();
  else if (k === 'd' || k === 'D') toggleDir();
  else if (k === 'a' || k === 'A') cycleFit();
  else if (k === 'Home') goPage(0);
  else if (k === 'End') goPage(RD.urls.length - 1);
  else if (vertical) {
    if (k === ' ' || k === 'PageDown') {
      if (v.scrollTop + v.clientHeight >= v.scrollHeight - 8) stepChapter(1);
      else v.scrollBy({ top: v.clientHeight * 0.9 });
    } else if (k === 'PageUp') v.scrollBy({ top: -v.clientHeight * 0.9 });
    else if (k === 'ArrowRight') stepChapter(1);
    else if (k === 'ArrowLeft') stepChapter(-1);
    else handled = false;
  } else {
    if (k === 'ArrowRight') RD.dir === 'rtl' ? prevPage() : nextPage();
    else if (k === 'ArrowLeft') RD.dir === 'rtl' ? nextPage() : prevPage();
    else if (k === ' ' || k === 'PageDown') nextPage();
    else if (k === 'PageUp' || k === 'Backspace') prevPage();
    else if ((k === 'ArrowDown' || k === 'ArrowUp') && v.scrollHeight > v.clientHeight + 4) handled = false;
    else if (k === 'ArrowDown') nextPage();
    else if (k === 'ArrowUp') prevPage();
    else handled = false;
  }
  if (handled) ev.preventDefault();
}

/* ═══════════════ Anime y donghua: listas ═══════════════ */
function animeCard(e) {
  const now = Date.now() / 1000;
  const av = aired(e);
  let badge = '';
  if (e.my === 'watching' && av != null && av > (e.progress || 0)) badge = '+' + (av - (e.progress || 0));
  else if (e.next && e.next.airingAt > now) badge = `EP ${e.next.episode} · ${timeLeft(e.next.airingAt - now)}`;
  const label = (MY.find(x => x[0] === e.my) || [])[1] || '';
  const el = card({
    cover: e.cover, title: e.title, badge: badge || (e.my === 'watching' ? '▶ VIENDO' : label),
    sub: `${label} · Ep. ${e.progress || 0}/${e.episodes || '?'}`,
    onclick: () => String(e.id).startsWith('web:') ? openSavedWebAnime(e) : openAnime(e.id)
  });
  el.classList.add('status-' + (e.my || 'none'));
  return el;
}

function viewAnimeList(kind) {
  applyDetections(false);
  const filter = LF[kind] || 'watching';
  const all = Object.values(S.anime).filter(a => a.kind === kind);
  const chips = h('div', { class: 'chips' }, [['all', 'TODOS'], ...MY].map(([id, label]) => {
    const n = id === 'all' ? all.length : all.filter(a => a.my === id).length;
    return h('button', { class: 'chip' + (filter === id ? ' on' : ''), text: `${label} ${n}`, onclick: () => { LF[kind] = id; render(); } });
  }));
  const now = Date.now() / 1000;
  const items = all.filter(a => filter === 'all' || a.my === filter).sort((a, b) => {
    const na = a.next && a.next.airingAt > now ? a.next.airingAt : Infinity;
    const nb = b.next && b.next.airingAt > now ? b.next.airingAt : Infinity;
    return (na - nb) || ((b.updatedAt || 0) - (a.updatedAt || 0));
  });
  const name = kind === 'donghua' ? 'donghua' : 'anime';
  const continuing = all.filter(a => a.my === 'watching').sort((a,b) => (b.updatedAt || 0) - (a.updatedAt || 0));
  return h('div', null,
    detectedBox(kind),
    continuing.length ? h('div', { class: 'continue-box' },
      h('div', { class: 'subhead' }, h('span', { text: '▶ CONTINUAR VIENDO' }), h('span', { class: 'grow' }), h('span', { class: 'dim', text: continuing.length + ' en seguimiento' })),
      h('div', { class: 'continue-row' }, continuing.slice(0, 6).map(animeCard))) : null,
    h('div', { class: 'bar' }, chips, h('span', { class: 'grow' }), btn('ACTUALIZAR', () => checkUpdates(true))),
    items.length ? h('div', { class: 'grid' }, items.map(animeCard))
      : empty(all.length ? 'No hay series en este estado.' : `Tu lista de ${name} está vacía.`,
        btn('EXPLORAR ' + name.toUpperCase(), () => go(kind, 'explore'), 'primary')));
}

function viewAnimeExplore(kind, tok) {
  const st = EX[kind] || (EX[kind] = { q: '', sort: 'TRENDING_DESC', items: [], page: 1, more: true });
  const sources = [{ id: 'todos', name: 'TODOS · combinar fuentes' }, { id: 'myanimelist', name: 'MyAnimeList · catálogo interno' }, ...(S.settings.sites || []).filter(x => x.types.includes(kind)).map(x => ({ id: x.id, name: x.name }))];
  st.provider = st.provider === 'anilist' ? 'todos' : (st.provider || 'todos');
  if (!sources.some(x => x.id === st.provider)) st.provider = 'todos';
  const provider = select(sources.map(x => [x.id, x.name]), st.provider);
  const q = h('input', { class: 'inp wide', type: 'search', placeholder: kind === 'donghua' ? 'Buscar donghua...' : 'Buscar anime...', value: st.q });
  const sort = select([
    ['TRENDING_DESC', 'Tendencia'], ['SEASON', 'Temporada actual'], ['POPULARITY_DESC', 'Más populares'],
    ['SCORE_DESC', 'Mejor valorados'], ['START_DATE_DESC', 'Más recientes']
  ], st.sort);
  const grid = h('div', { class: 'grid' });
  const status = h('div', { class: 'center dim' });
  const more = btn('CARGAR MÁS', () => load(false));
  more.hidden = true;

  async function load(reset) {
    const season = st.sort === 'SEASON' && !st.q ? currentSeason() : null;
    const vars = {
      page: reset ? 1 : st.page, search: st.q || null, country: COUNTRY[kind],
      sort: st.q ? [st.sort === 'SEASON' ? 'POPULARITY_DESC' : st.sort] : [st.sort === 'SEASON' ? 'POPULARITY_DESC' : st.sort],
      season: season ? season.season : null, year: season ? season.year : null
    };
    let showingSaved = false;
    if (reset) {
      st.items = []; st.page = 1; st.more = true; grid.textContent = '';
      const saved = S.catCache && S.catCache[catKey(vars)];
      if (saved && saved.length) { saved.forEach(m => grid.append(anyCard(m))); showingSaved = true; }
    }
    more.hidden = true;
    status.textContent = showingSaved ? 'Mostrando copia guardada · actualizando...' : 'Cargando...';
    try {
      let r, list;
      if (st.provider === 'todos') {
        list = await provBrowse(kind, st.q);
        r = { Page: { media: list, pageInfo: { hasNextPage: false }, source: 'sitios' } };
      } else if (st.provider !== 'myanimelist' && PROV_CATALOG[st.provider]) {
        list = (await provCatalog(st.provider, st.q)).map(x => ({_prov:true,id:'prov:'+normTxt(x.title),kind,title:x.title,cover:x.cover,sites:[{site:x.site,url:x.url}]}));
        r = { Page: { media: list, pageInfo: { hasNextPage: false }, source: PROVIDER_RULES[st.provider].name } };
      } else {
        r = await al(Q_BROWSE, vars); list = r.Page.media;
      }
      if (tok !== RT) return;
      if (showingSaved) grid.textContent = '';
      st.items.push(...list);
      st.page++;
      st.more = r.Page.pageInfo.hasNextPage;
      const pairs = [];
      list.forEach(m => { const el = anyCard(m); grid.append(el); if (st.q && !m._prov && pairs.length < 8) pairs.push([m, el]); });
      if (pairs.length) annotateAvailability(pairs, () => tok === RT);
      status.textContent = !st.items.length ? 'Sin resultados.' : r.Page.source === 'sitios' ? 'Multifuente activo · resultados combinados sin duplicados. Revisa AJUSTES > ESTADO ANIME para ver qué fuente respondió.' : '';
      more.hidden = !st.more;
    } catch (e) {
      if (tok !== RT) return;
      status.textContent = showingSaved ? 'No se pudo actualizar; se muestra la última copia guardada.' : '';
      status.append(errorBox(e, () => load(!st.items.length)));
    }
  }

  const run = () => { st.q = q.value.trim(); st.sort = sort.value; st.provider = provider.value; load(true); };
  provider.addEventListener('change', () => { st.provider = provider.value; sort.hidden = !['todos','myanimelist'].includes(st.provider); renderSitesBar(); load(true); });
  q.addEventListener('keydown', ev => { if (ev.key === 'Enter') run(); });
  sort.addEventListener('change', run);

  if (st.items.length) {
    st.items.forEach(m => grid.append(anyCard(m)));
    more.hidden = !st.more;
  } else {
    load(true);
  }

  return h('div', null,
    h('div', { class: 'bar' }, provider, q, btn('BUSCAR', run, 'primary'), sort, h('span', { class: 'grow' }),
      h('span', { class: 'dim', text: (kind === 'donghua' ? 'Animación china' : 'Animación japonesa') + ' · V83 multifFuente · selecciona TODOS o un sitio concreto' })),
    grid, status, h('div', { class: 'center' }, more));
}

function alCard(m) {
  const e = S.anime[m.id];
  const now = Date.now() / 1000;
  const n = m.nextAiringEpisode;
  return card({
    cover: m.coverImage && m.coverImage.large ? media.img(m.coverImage.large) : '',
    title: alTitle(m),
    sub: [FMT[m.format], m.episodes ? m.episodes + ' ep.' : null, m.seasonYear, m.averageScore ? m.averageScore + '%' : null].filter(Boolean).join(' · '),
    badge: n && n.airingAt > now ? `EP ${n.episode} · ${timeLeft(n.airingAt - now)}` : '',
    mark: e ? '✓' : '',
    onclick: () => openAnime(m.id)
  });
}

/* ═══════════════ V60 · Match MyAnimeList ↔ proveedores ═══════════════ */
const PROVIDER_RULES={
 zdef12:{name:'Crunchyroll',kind:'anime',official:true,render:true,home:'https://www.crunchyroll.com/',search:q=>'https://www.crunchyroll.com/es/search?q='+encodeURIComponent(q),links:['/series/']},
 zdef07:{name:'TioAnime',kind:'anime',home:'https://tioanime.com/',search:q=>'https://tioanime.com/directorio?q='+encodeURIComponent(q),links:['/anime/','/ver/'],series:p=>/^\/anime\/[a-z0-9][a-z0-9-]{1,}\/?$/i.test(p),episode:p=>/^\/ver\/[^/]+-\d+(?:\.\d+)?\/?$/i.test(p)},
 zdef08:{name:'JKAnime',kind:'anime',home:'https://jkanime.net/',search:q=>'https://jkanime.net/buscar/'+encodeURIComponent(q)+'/',links:['/']},
 zdef09:{name:'AnimeFLV',kind:'anime',home:'https://animeflv.or.at/',search:q=>'https://animeflv.or.at/?s='+encodeURIComponent(q),links:['/anime/','/ver/']},
 zdef10:{name:'TioDonghua',kind:'donghua',home:'https://tiodonghua.lat/',search:q=>'https://tiodonghua.lat/?s='+encodeURIComponent(q),links:['/donghua/']},
 zdef11:{name:'MundoDonghua',kind:'donghua',home:'https://www.mundodonghua.com/',search:q=>'https://www.mundodonghua.com/busquedas/'+encodeURIComponent(normTxt(q).replace(/\s+/g,'-')),links:['/donghua/','/ver/']}
};
const PMATCH=new Map();
const PMATCH_TTL=30*60*1000;
function titleVariants(m){return [...new Set([alTitle(m),m.title&&m.title.romaji,m.title&&m.title.english,m.title&&m.title.native,...(m.synonyms||[])].filter(Boolean))];}
function seasonHint(t){
 const n=normTxt(t); let m;
 // Explicit S4 / Season 4 / 4th Season / temporada 4
 m=/(?:season|temporada)\s*(\d{1,2})\b/i.exec(n)||/\bs(?:eason)?\s*(\d{1,2})\b/i.exec(n)||/\b(\d{1,2})(?:st|nd|rd|th)\s+season\b/i.exec(n);
 if(m)return +m[1];
 // Trailing standalone number in title, e.g. "KonoSuba 4". Do not use years.
 m=/\b(\d{1,2})\s*$/.exec(n);if(m&&+m[1]>=2&&+m[1]<=20)return +m[1];
 const roman={ii:2,iii:3,iv:4,v:5,vi:6,vii:7,viii:8,ix:9,x:10};m=/\b(ii|iii|iv|v|vi|vii|viii|ix|x)\s*$/.exec(n);return m?roman[m[1]]:null;
}
function sequelWords(t){const n=normTxt(t);return {part:(/(?:part|cour)\s*(\d+)/.exec(n)||[])[1]||null,movie:/\b(movie|pelicula|film)\b/.test(n),ova:/\b(ova|oad)\b/.test(n),special:/\b(special|especial)\b/.test(n)};}
function seriesIdentity(m){const vars=titleVariants(m),seasons=vars.map(seasonHint).filter(x=>x!=null),season=seasons.length?Math.max(...seasons):null;const years=[m.seasonYear,m.startDate&&m.startDate.year].filter(Boolean);return {vars,season,year:years[0]||null,format:m.format||'',flags:sequelWords(vars.join(' '))};}
function identityTokens(t){return normTxt(t).split(' ').filter(w=>w.length>2&&!['the','and','season','temporada','part','cour','anime','movie','film','ova','oad','special','especial'].includes(w)&&!/^\d+$/.test(w));}
function scoreCandidate(title,m){
 const I=seriesIdentity(m),n=normTxt(title),ct=identityTokens(title);let best=-100,matchedVariant='';
 for(const v of I.vars){
  const x=normTxt(v);if(!x)continue;const vt=identityTokens(v);if(!vt.length||!ct.length)continue;
  const common=vt.filter(w=>ct.includes(w)).length, recall=common/vt.length, precision=common/ct.length, overlap=(2*recall*precision)/(recall+precision||1);
  let sc=Math.round(overlap*100);
  if(n===x)sc=120;else if((n.includes(x)||x.includes(n))&&Math.min(recall,precision)>=0.72)sc=Math.max(sc,102);
  // Require at least 2 meaningful shared tokens for multi-word titles. Prevents Rebuild World -> Another World.
  if(vt.length>=2&&common<2)sc=-100;
  if(sc>best){best=sc;matchedVariant=v;}
 }
 const cs=seasonHint(title);
 if(I.season!=null&&cs!=null&&I.season!==cs)return -100;
 if(I.season!=null&&cs===I.season)best+=25;
 if(I.season!=null&&cs==null)best-=22;
 if(I.season==null&&cs!=null&&cs>1)best-=18;
 const f=sequelWords(title);if(I.flags.movie!==f.movie)best-=25;if(I.flags.ova!==f.ova)best-=25;if(I.flags.special!==f.special)best-=20;if(I.flags.part&&f.part&&I.flags.part!==f.part)best-=25;
 return best;
}
function isProviderDetail(rule,url){
 try{
  const u=new URL(url),home=new URL(rule.home);if(u.hostname.replace(/^www\./,'')!==home.hostname.replace(/^www\./,''))return false;
  const p=u.pathname.replace(/\/+$/,'')||'/';if(p==='/'||/\/(buscar|browse|directorio|animes?|donghuas?|inicio|home|search)$/.test(p))return false;
  if(/[?&](q|search|s)=/i.test(url))return false;
  if(rule.name==='Crunchyroll')return /^\/(?:[a-z]{2}(?:-[a-z]{2})?\/)?series\/[A-Z0-9]+(?:\/|$)/i.test(p);
  if(rule.name==='TioAnime')return rule.series ? rule.series(p) : /^\/anime\/[a-z0-9][a-z0-9-]{1,}\/?$/i.test(p);
  if(rule.name==='JKAnime'){const s=p.split('/').filter(Boolean);return s.length===1&&/^[a-z0-9][a-z0-9-]{2,}$/i.test(s[0])&&!JK_RESERVED.test(s[0]);}
  if(rule.name==='AnimeFLV')return /^\/(?:anime|animes|serie|series)\/[^/?#]{2,}\/?$/i.test(p)&&!/^\/(?:anime|animes|serie|series)\/?$/i.test(p);
  if(rule.name==='TioDonghua')return /^\/donghua\/[^/]+/i.test(p)||/\/[^/]+-episodio-/i.test(p);
  if(rule.name==='MundoDonghua')return /^\/(donghua|ver)\/[^/]+/i.test(p);
  return p!=='/';
 }catch{return false;}
}
function candidateDetailUrl(a,box,rule,base){
 const links=[a,...box.querySelectorAll('a[href]')];
 const good=[];
 for(const x of links){const u=absUrl(x.getAttribute('href'),base);if(u&&isProviderDetail(rule,u))good.push(u);}
 good.sort((a,b)=>new URL(b).pathname.length-new URL(a).pathname.length);
 return good[0]||null;
}
/* V77 · Documento de un proveedor. Crunchyroll (oficial) se carga en la pestaña oculta con TU sesión;
   los demás siguen con la consulta segura (sin scripts ni anuncios). */
async function provDoc(rule,url){
  if(rule.render){
    const r=await withTimeout(Z.call('web.render',{url,wait:12000}),45000,rule.name+' no respondió');
    const html=(r&&r.body)||'';
    if(/challenge-platform|cf-chl|cf_chl|Just a moment|Un momento|Verifying you are human|Verificando que eres/i.test(html)&&!/\/series\/[A-Z0-9]/i.test(html))
      throw new Error('Verificación de Cloudflare pendiente');
    return {doc:new DOMParser().parseFromString(html,'text/html'),url:(r&&r.url)||url,scripts:[]};
  }
  const sr=await Z.call('web.safeGet',{url,origin:rule.home});
  if(!sr||sr.status<200||sr.status>=400)throw new Error('HTTP '+(sr&&sr.status));
  return {doc:new DOMParser().parseFromString(sr.body||'','text/html'),url:sr.url||url,scripts:sr.scripts||[]};
}
function extractProviderEpisodes(rule,d){
  const nums=[];
  const scriptsText=(d.scripts||[]).join('\n');
  // 1) TioAnime / clones: var episodes = [28,27,...,1]; o [[28,...],[27,...]]
  const epVar=/\b(?:var|let|const)\s+episodes\s*=\s*(\[[\s\S]{0,60000}?\])\s*;/.exec(scriptsText);
  if(epVar){
    try{
      const arr=JSON.parse(epVar[1]);
      if(Array.isArray(arr)){
        for(const it of arr){
          const v=Array.isArray(it)?Number(it[0]):Number(it);
          if(Number.isFinite(v)&&v>0&&v<10000)nums.push(v);
        }
      }
    }catch{
      const mm=epVar[1].match(/\d+(?:\.\d+)?/g)||[];
      for(const x of mm){const v=+x;if(v>0&&v<10000)nums.push(v);}
    }
  }
  // 2) JKAnime / fichas con etiqueta "Episodios: 28" / "Episodes: 28"
  for(const el of d.doc.querySelectorAll('li,span,div,p')){
    const t=(el.textContent||'').trim();
    if(t.length>48)continue;
    const m=/^(?:episodios?|episodes?|total\s+de\s+episodios?)\s*:\s*(\d{1,4})\b/i.exec(t);
    if(m){const v=+m[1];if(v>0&&v<10000)nums.push(v);}
  }
  // 3) Enlaces directos a episodios ("Episodio 12", "Cap. 5", etc.)
  for(const a of d.doc.querySelectorAll('a[href]')){
    const txt=cleanTitle(a.textContent||'');
    const mm=/(?:episodio|episode|cap[ií]tulo|cap\.?|ep\.?)\s*#?\s*(\d+(?:\.\d+)?)/i.exec(txt);
    if(mm){const ep=+mm[1];if(ep>0&&ep<10000)nums.push(ep);}
  }
  // 4) Crunchyroll: tarjetas y enlaces /watch/
  if(rule.render){
    const seen=new Set();
    for(const a of d.doc.querySelectorAll('a[href*="/watch/"]')){
      const h=(a.getAttribute('href')||'').replace(/[?#].*$/,'');
      if(!h||seen.has(h))continue;
      seen.add(h);
      const em=/\bE\s?(\d{1,4})\b/i.exec(a.textContent||'')||/\bepisodio\s*(\d{1,4})\b/i.exec(a.getAttribute('aria-label')||'');
      if(em)nums.push(+em[1]);
    }
    if(!nums.length&&seen.size)nums.push(seen.size);
  }
  return nums.length?Math.max(...nums):null;
}
async function providerMatch(rule,m){
 const key=rule.name+':'+m.id,hit=PMATCH.get(key);if(hit&&Date.now()-hit.at<PMATCH_TTL)return hit.value;
 const task=(async()=>{try{
  const vars=titleVariants(m), candidates=[], seenCandidates=new Set();
  // Proveedores como Crunchyroll suelen publicar el título inglés mientras otros sitios usan romaji.
  // Probamos varios títulos de AniList y unimos resultados por URL, manteniendo el mejor score.
  const queries=[...new Set(vars.map(cleanTitle).filter(Boolean))].slice(0,6);
  let searchOk=false;
  for(const q of queries){
   let r;try{r=await provDoc(rule,rule.search(q));searchOk=true;}catch(err){continue;}
   for(const a of r.doc.querySelectorAll('a[href]')){const rawUrl=absUrl(a.getAttribute('href'),r.url);if(!rawUrl)continue;let u;try{u=new URL(rawUrl)}catch{continue}if(u.hostname.replace(/^www\./,'')!==new URL(rule.home).hostname.replace(/^www\./,''))continue;
    const box=a.closest('article,li,[class*="item"],[class*="card"],div')||a,title=cleanTitle(a.getAttribute('title')||firstText(box,['h1','h2','h3','h4','[class*="title"]','[class*="name"]'])||a.textContent),url=candidateDetailUrl(a,box,rule,r.url);if(!url)continue;const score=scoreCandidate(title,m);if(score>=78){const k=url.replace(/[?#].*$/,'');if(!seenCandidates.has(k)){seenCandidates.add(k);candidates.push({url,title,score,box,query:q});}else{const old=candidates.find(x=>x.url.replace(/[?#].*$/,'')===k);if(old&&score>old.score){old.score=score;old.title=title;old.query=q;}}}}
  }
  if(!searchOk)throw new Error('Búsqueda no disponible');
  animeHealth(rule.name,true);
  candidates.sort((a,b)=>b.score-a.score);const best=candidates[0];if(!best)return {site:rule.name,available:false,episodes:null,url:rule.search(vars[0]),note:'Sin coincidencia segura'};
  let episodes=null, detailUrl=best.url;
  try{
   const d=await provDoc(rule,best.url);
   // webDoc reports the final URL after redirects. Keep it only when it remains a detail page.
   const finalUrl=d.url||best.url, home=new URL(rule.home), fu=new URL(finalUrl);
   const isHome=(fu.origin+fu.pathname.replace(/\/$/,''))===(home.origin+home.pathname.replace(/\/$/,''));
   if(!isHome && isProviderDetail(rule,finalUrl)) detailUrl=finalUrl;
   const pageTitle=cleanTitle(firstText(d.doc,['h1','h2','.title','[class*=title]'])||best.title),pageScore=scoreCandidate(pageTitle,m);
   if(pageScore<78)throw new Error('La ficha encontrada no corresponde al anime seleccionado');
   episodes=extractProviderEpisodes(rule,d);
  }catch{}
  return {site:rule.name,official:!!rule.official,partialEps:!!rule.render,available:true,episodes,url:detailUrl,title:best.title,score:best.score,note:(rule.official?'Proveedor oficial · ':'')+(best.score>=125?'Temporada exacta':best.score>=95?'Coincidencia alta':'Coincidencia probable')};
 }catch(e){const msg=String(e&&e.message||e||'').replace(/^Error:\s*/,'');animeHealth(rule.name,false,msg);return {site:rule.name,available:false,episodes:null,url:rule.search(alTitle(m)),note:msg.includes('Cloudflare')?'Verificación pendiente: abre '+rule.home.replace(/^https:\/\/(www\.)?/,'')+' en una pestaña, pásala y reintenta':msg.includes('Dirección no permitida')?'Conector bloqueado':msg.includes('403')?'Bloqueo 403 / verificación':msg.includes('404')?'Búsqueda no disponible':'No respondió'};}})();PMATCH.set(key,{at:Date.now(),value:task});return task;
}
function adjustUpcoming(r,m){
 if(m.status!=='NOT_YET_RELEASED')return r;
 if(r.available&&r.score<95){r.available=false;r.note='Aún no estrenado · coincidencia insuficiente';}
 else if(!r.available&&!/^Aún no estrenado/.test(r.note))r.note='Aún no estrenado · '+r.note;
 return r;
}
async function providerMatches(m){
 const kind=kindOf(m),rules=Object.values(PROVIDER_RULES).filter(x=>x.kind===kind);
 return (await Promise.all(rules.map(r=>providerMatch(r,m)))).map(r=>adjustUpcoming(r,m));
}
function availText(r){
 if(!r.available)return 'No encontrado · '+r.note;
 const eps=r.episodes!=null?(r.partialEps?' · '+r.episodes+' episodios (temporada mostrada)':' · '+r.episodes+' episodios disponibles'):' · disponible, episodios sin determinar';
 return r.note+eps;
}
function providerAvailabilityBox(m,onEpisodes){
 const kind=kindOf(m),rules=Object.values(PROVIDER_RULES).filter(x=>x.kind===kind);
 const box=h('div',{class:'provider-match'},h('div',{class:'subhead'},h('span',{text:'DISPONIBILIDAD EN MIS SITIOS'})));
 for(const rule of rules){
  const row=h('div',{class:'ch'},h('div',{class:'chl'},h('div',{class:'cht',text:rule.name+(rule.official?' · oficial':'')}),h('div',{class:'chs',text:rule.render?'Buscando con tu sesión...':'Buscando...'})));
  box.append(row);
  providerMatch(rule,m).then(res=>{
   const r=adjustUpcoming({...res},m);if(r.available&&Number.isFinite(Number(r.episodes))&&Number(r.episodes)>0&&onEpisodes)onEpisodes(Number(r.episodes));row.textContent='';
   row.append(h('div',{class:'chl',onclick:()=>{if(r.available)openSame(r.url)}},h('div',{class:'cht',text:r.site+(r.official?' · oficial':'')}),h('div',{class:'chs',text:availText(r)})),
    r.available?h('button',{class:'icon',text:'↗',onclick:()=>openSame(r.url)}):btn('REINTENTAR',()=>{PMATCH.delete(rule.name+':'+m.id);box.replaceWith(providerAvailabilityBox(m,onEpisodes));}));
  });
 }
 return box;
}

/* ═══════════════ Anime y donghua: ficha ═══════════════ */
function openSavedWebAnime(e) {
  if (!e) return;
  const kind = e.kind === 'donghua' ? 'donghua' : 'anime';
  const body = showDetail((kind === 'donghua' ? 'DONGHUA' : 'ANIME') + ' · GUARDADO');
  LASTD = { t: 'savedWebAnime', id: e.id };
  const watch = btn('', () => {
    e.my = e.my === 'watching' ? 'paused' : 'watching';
    e.updatedAt = Date.now(); save(); paint();
  }, 'primary');
  function paint() { watch.textContent = e.my === 'watching' ? '✓ VIENDO AHORA' : '▶ ESTOY VIENDO'; }
  paint();
  const progText=h('span',{class:'n'});
  const paintProg=()=>{progText.textContent=`EP. ${e.progress||0} / ${e.episodes||'?'}`;};
  const bump=d=>{e.progress=Math.max(0,(e.progress||0)+d);if(e.my==='planning'||e.my==='paused')e.my='watching';e.updatedAt=Date.now();save();paint();paintProg();};
  paintProg();
  // Fichas web: resolver AniList y cargar la ficha completa (incluye temporadas/continuaciones).
  const hydrateAniList = async () => {
    try {
      let aid=Number(e.anilistId);
      if(!Number.isSafeInteger(aid)){
        const r=await al(Q_BROWSE,{page:1,search:e.title,sort:['SEARCH_MATCH']});
        const candidates=(r.Page&&r.Page.media)||[],wanted=cleanTitle(e.title).toLowerCase();
        const exact=candidates.find(m=>{const got=cleanTitle(alTitle(m)).toLowerCase();return got===wanted||got.includes(wanted)||wanted.includes(got);})||candidates[0];
        if(!exact)return; aid=exact.id; e.anilistId=aid; save();
      }
      const full=await al(Q_MEDIA,{id:aid});
      if(!full||!full.Media)return;
      const m=full.Media;
      if(m.episodes)e.episodes=m.episodes;
      e.cover=e.cover||(m.coverImage&&m.coverImage.large)||''; save(); paintProg();
      const host=body.querySelector('[data-anilist-relations]');
      if(host){host.textContent='';const rel=seasonsBlock(m);host.append(rel||h('div',{class:'dim',text:'AniList no registra otra temporada o continuación relacionada para este título.'}));}
      const avail=body.querySelector('[data-provider-hydrated]');
      if(avail){avail.textContent='';avail.append(providerAvailabilityBox(m,n=>{if(!e.episodes||n>e.episodes){e.episodes=n;save();paintProg();}}));}
    }catch(err){const host=body.querySelector('[data-anilist-relations]');if(host){host.textContent='';host.append(h('div',{class:'dim',text:'No se pudieron cargar las temporadas desde AniList: '+err.message}));}}
  };
  body.append(h('div',{style:'display:flex;gap:24px;padding:16px;flex-wrap:wrap;align-items:flex-start'},
    h('div',{style:'width:220px;flex:none'},
      e.cover?h('img',{src:e.cover,alt:'',style:'width:100%;border-radius:6px;display:block'}):h('div',{class:'nocv',style:'height:300px',text:initials(e.title||'')}),
      h('div',{style:'margin-top:10px'},watch)),
    h('div',{style:'flex:1;min-width:260px'},
      h('h1',{text:e.title||'Sin título'}),
      h('div',{class:'dim',text:'Ficha guardada localmente. No necesita consultar MyAnimeList para abrirse.'}),
      h('div',{class:'prog'},btn('−',()=>bump(-1)),progText,btn('+',()=>bump(1))),
      h('div',{'data-anilist-relations':'1'},loading()),
      h('div',{'data-provider-hydrated':'1'},loading()))));
  hydrateAniList();
}

async function openAnime(id) {
  const body = showDetail('ANIME · MYANIMELIST');
  LASTD = { t: 'anime', id };
  const tok = ++DT;
  body.append(loading());
  try {
    const r = await al(Q_MEDIA, { id });
    if (tok !== DT) return;
    renderAnimeDetail(body, r.Media);
  } catch (e) {
    if (tok !== DT) return;
    body.textContent = '';
    body.append(h('div', { style: 'padding:16px' }, errorBox(e, () => openAnime(id))));
  }
}

const MY_TO_AL={watching:'CURRENT',planning:'PLANNING',paused:'PAUSED',completed:'COMPLETED',dropped:'DROPPED'};
async function pushAniListEntry(mediaId,e){
 if(!Number.isSafeInteger(Number(mediaId))||!e)return;
 try{await Z.call('anilist.graphql',{query:Q_SAVE_LIST,variables:{mediaId:Number(mediaId),status:MY_TO_AL[e.my]||'CURRENT',progress:Math.max(0,e.progress||0),score:Number(e.score||0)}});e.anilistSyncedAt=Date.now();save();}
 catch(err){if(!/Unauthorized|Invalid token|401/i.test(String(err.message||err)))toast('Guardado localmente · AniList no se pudo sincronizar: '+err.message,5000);}
}
function seasonsBlock(m){
 const edges=m.relations&&m.relations.edges||[];
 const allowed=new Set(['PREQUEL','SEQUEL','PARENT','SIDE_STORY','ALTERNATIVE']);
 const rows=edges.filter(x=>x&&x.node&&allowed.has(x.relationType)&&['TV','TV_SHORT','ONA','OVA','SPECIAL'].includes(x.node.format));
 if(!rows.length)return null;
 const order={PREQUEL:0,PARENT:1,SEQUEL:2,SIDE_STORY:3,ALTERNATIVE:4};rows.sort((a,b)=>(order[a.relationType]??9)-(order[b.relationType]??9)||(a.node.seasonYear||9999)-(b.node.seasonYear||9999));
 const labels={PREQUEL:'TEMPORADA / HISTORIA ANTERIOR',SEQUEL:'SIGUIENTE TEMPORADA / CONTINUACIÓN',PARENT:'SERIE PRINCIPAL',SIDE_STORY:'HISTORIA SECUNDARIA',ALTERNATIVE:'VERSIÓN ALTERNATIVA'};
 return h('div',null,h('div',{class:'subhead'},h('span',{text:'TEMPORADAS Y CONTINUACIONES'})),h('div',{class:'grid'},rows.map(x=>card({cover:x.node.coverImage&&x.node.coverImage.large?media.img(x.node.coverImage.large):'',title:alTitle(x.node),sub:(labels[x.relationType]||x.relationType)+' · '+(x.node.episodes?x.node.episodes+' ep.':'episodios ?')+(x.node.seasonYear?' · '+x.node.seasonYear:''),onclick:()=>openAnime(x.node.id)}))));
}

function renderAnimeDetail(body, m) {
  body.textContent = '';
  $('#detail .dhead .t').textContent = (kindOf(m) === 'donghua' ? 'DONGHUA' : 'ANIME') + ' · ANILIST';
  const ent = () => S.anime[m.id];
  if (ent()) { syncAnime(ent(), m); save(); }

  const statusSel = select([['', '— No está en mi lista —'], ...MY.map(([v, l]) => [v, l.charAt(0) + l.slice(1).toLowerCase()])], ent() ? ent().my : '');
  const watchBtn = btn('', () => {
    let e = ent();
    if (!e) { e = S.anime[m.id] = { id: m.id, progress: 0, addedAt: Date.now(), my: 'watching' }; syncAnime(e, m); }
    else e.my = e.my === 'watching' ? 'paused' : 'watching';
    e.updatedAt = Date.now(); statusSel.value = e.my; save(); pushAniListEntry(m.id,e); paintProg(); paintWatch();
  }, 'primary');
  function paintWatch() {
    const watching = ent() && ent().my === 'watching';
    watchBtn.textContent = watching ? '✓ VIENDO AHORA' : '▶ MARCAR COMO VIENDO';
    watchBtn.classList.toggle('watching', !!watching);
  }
  statusSel.addEventListener('change', () => {
    const v = statusSel.value;
    if (!v) {
      delete S.anime[m.id];
      Z.call('anilist.graphql',{query:Q_LIST_ENTRY,variables:{mediaId:Number(m.id)}}).then(r=>{if(r.MediaList&&r.MediaList.id)return Z.call('anilist.graphql',{query:Q_DELETE_LIST,variables:{id:r.MediaList.id}});}).catch(()=>{});
    } else {
      const e = S.anime[m.id] || (S.anime[m.id] = { id: m.id, progress: 0, addedAt: Date.now() });
      syncAnime(e, m);
      e.my = v;
      if (v === 'completed' && e.episodes) e.progress = e.episodes;
      e.updatedAt = Date.now();
    }
    save();
    const ee=ent(); if(ee) pushAniListEntry(m.id,ee);
    paintProg();
    paintWatch();
  });

  const progText = h('span', { class: 'n' });
  const prog = h('div', { class: 'prog' }, btn('−', () => bump(-1)), progText, btn('+', () => bump(1)));
  function bump(d) {
    let e = ent();
    if (!e) {
      e = S.anime[m.id] = { id: m.id, progress: 0, addedAt: Date.now(), my: 'watching' };
      syncAnime(e, m);
      statusSel.value = 'watching';
    }
    const max = e.episodes || 9999;
    e.progress = Math.min(max, Math.max(0, (e.progress || 0) + d));
    if (e.my === 'planning' && e.progress > 0) { e.my = 'watching'; statusSel.value = 'watching'; }
    if (e.episodes && e.progress >= e.episodes && e.status === 'FINISHED' && e.my !== 'completed') {
      if (confirm('Llegaste al último episodio. ¿Marcar esta temporada como Completada?')) {
        e.my = 'completed'; statusSel.value = 'completed'; toast('¡Temporada completada!');
      }
    }
    e.updatedAt = Date.now();
    save();
    pushAniListEntry(m.id,e);
    paintProg();
    paintWatch();
  }
  function paintProg() {
    const e = ent();
    progText.textContent = `EP. ${e ? e.progress || 0 : 0} / ${m.episodes || '?'}`;
    prog.style.opacity = e ? '1' : '.5';
  }

  const now = Date.now() / 1000;
  const next = m.nextAiringEpisode;
  const desc = h('div', { class: 'desc', text: stripHtml(m.description) || 'Sin descripción.' });
  const more = h('button', { class: 'more', text: 'VER MÁS', onclick: () => { desc.classList.toggle('open'); more.textContent = desc.classList.contains('open') ? 'VER MENOS' : 'VER MÁS'; } });

  const isYt = l => /youtube|youtu\.be/i.test(l.site + ' ' + l.url);
  const streaming = (m.externalLinks || []).filter(l => l.type === 'STREAMING').sort((a, b) => isYt(a) - isYt(b));
  const other = (m.externalLinks || []).filter(l => l.type !== 'STREAMING');
  const trailer = m.trailer && m.trailer.id
    ? (m.trailer.site === 'youtube' ? 'https://www.youtube.com/watch?v=' + m.trailer.id
      : m.trailer.site === 'dailymotion' ? 'https://www.dailymotion.com/video/' + m.trailer.id : null)
    : null;

  const cover = h('div', { class: 'cv' });
  if (m.coverImage && m.coverImage.large) cover.append(h('img', { src: media.img(m.coverImage.large), alt: '' }));
  else cover.append(h('div', { class: 'nocv', text: initials(alTitle(m)) }));

  const eps = (m.streamingEpisodes || []);
  const studio = m.studios && m.studios.nodes && m.studios.nodes[0] ? m.studios.nodes[0].name : null;

  paintProg();
  paintWatch();

  body.append(
    m.bannerImage ? h('div', { class: 'banner', style: `background-image:url("${media.img(m.bannerImage)}")` }) : null,
    h('div', { class: 'dbody' },
      h('div', { class: 'dside' }, cover,
        watchBtn, h('div', { class: 'dim', text: 'MI LISTA' }), statusSel, prog,
        m.siteUrl ? btn('ABRIR EN MYANIMELIST ↗', () => openUrl(m.siteUrl)) : null,
        mySitesBox(kindOf(m), alTitle(m), () => S.anime[m.id], () => {
          let e = S.anime[m.id];
          if (!e) {
            e = S.anime[m.id] = { id: m.id, progress: 0, addedAt: Date.now(), my: 'planning' };
            syncAnime(e, m);
            statusSel.value = 'planning';
            paintProg();
          }
          return e;
        }),
        trailer ? btn('TRÁILER (NO ES EL EPISODIO) ↗', () => openUrl(trailer)) : null),
      h('div', { class: 'dmain' },
        h('h1', { text: alTitle(m) }),
        m.title.native && m.title.native !== alTitle(m) ? h('div', { class: 'dim', style: 'margin:-2px 0 8px', text: m.title.native }) : null,
        h('div', { class: 'meta' }, [FMT[m.format], AL_STATUS[m.status], m.episodes ? m.episodes + ' episodios' : null,
          m.duration ? m.duration + ' min' : null, m.seasonYear, studio, m.averageScore ? 'Puntuación ' + m.averageScore + '%' : null,
          m.countryOfOrigin === 'CN' ? 'China' : m.countryOfOrigin === 'JP' ? 'Japón' : m.countryOfOrigin]
          .filter(Boolean).map(x => h('span', { text: x }))),
        (m.genres || []).length ? h('div', { class: 'tags' }, m.genres.map(g => h('span', { class: 'tag', text: g }))) : null,
        next ? h('div', { class: 'next', text: `Próximo: episodio ${next.episode} — ${fmtWhen(next.airingAt)} (en ${timeLeft(next.airingAt - now)})` }) : null,
        !next && m.status === 'RELEASING' && m.broadcast ? (() => { const t = nextBroadcast(m.broadcast); return h('div', { class: 'next', text: `Emisión semanal: ${BC_ES[m.broadcast.di]} ${String(m.broadcast.hh).padStart(2, '0')}:${String(m.broadcast.mi).padStart(2, '0')} (hora de Japón) · próxima emisión: ${fmtWhen(t)} (en ${timeLeft(t - now)}) · según MyAnimeList` }); })() : null,
        desc, more,
        seasonsBlock(m),
        providerAvailabilityBox(m),
        h('div', { class: 'subhead' }, h('span', { text: 'DÓNDE VERLO (OFICIAL)' })),
        h('div', { class: 'dim', style: 'margin-bottom:8px', text: 'Los episodios se ven en la plataforma oficial. Los enlaces de YouTube suelen ser el canal del estudio: a veces solo tienen tráilers o están bloqueados en tu país.' }),
        streaming.length
          ? h('div', { class: 'links' }, streaming.map(l => btn(`${l.site}${isYt(l) ? ' · CANAL' : ''}${l.language ? ' (' + l.language + ')' : ''} ↗`, () => openUrl(l.url), isYt(l) ? '' : 'primary')))
          : h('div', { class: 'dim', text: 'MyAnimeList no tiene plataformas oficiales registradas para esta serie en tu región o en general.' }),
        eps.length ? h('div', { class: 'subhead' }, h('span', { text: `EPISODIOS OFICIALES · ${eps.length}` }), h('span', { class: 'grow' }), h('span', { class: 'dim', text: 'cada uno abre el episodio exacto' })) : null,
        eps.length ? h('div', { class: 'chlist' }, eps.map(ep => h('div', { class: 'ch' },
          h('div', { class: 'chl', onclick: () => openUrl(ep.url) },
            h('div', { class: 'cht', text: ep.title }), h('div', { class: 'chs', text: ep.site + ' ↗' }))))) : null,
        other.length ? h('div', { class: 'subhead' }, h('span', { text: 'ENLACES' })) : null,
        other.length ? h('div', { class: 'links' }, other.map(l => btn(l.site + ' ↗', () => openUrl(l.url)))) : null)));

  paintProg();
  requestAnimationFrame(() => { if (desc.scrollHeight <= desc.clientHeight + 2) more.hidden = true; });
}

/* ═══════════════ Vídeo local ═══════════════ */
function viewVideoLocal(kind) {
  const list = Object.values(S.videos).filter(v => v.kind === kind && !v.srv)
    .sort((a, b) => (b.lastAt || b.addedAt || 0) - (a.lastAt || a.addedAt || 0));
  const cards = list.map(v => {
    const seen = v.episodes.filter(e => v.watched[e.id]).length;
    return card({ title: v.title, sub: `${seen}/${v.episodes.length} vistos`, onclick: () => openVideoSeries(v.key) });
  });
  return h('div', null,
    h('div', { class: 'bar' },
      btn('+ AÑADIR CARPETA', () => addVideo(kind, 'folder'), 'primary'),
      btn('+ AÑADIR ARCHIVOS', () => addVideo(kind, 'files')),
      h('span', { class: 'grow' }),
      h('span', { class: 'dim', text: 'MP4 y WebM siempre funcionan. MKV depende de los códecs (H.264 sí; HEVC/H.265 no).' })),
    list.length ? h('div', { class: 'grid' }, cards) : empty('No has añadido vídeos locales todavía.'));
}

async function addVideo(kind, mode) {
  try {
    const r = await Z.call('local.addVideo', { kind: mode });
    if (!r) return;
    if (!r.episodes.length) { toast('No se encontraron vídeos', 4000); return; }
    const key = (r.fixed ? 'vf:' : 'vd:') + (r.fixed ? r.episodes[0].id : r.path);
    const v = S.videos[key] || (S.videos[key] = { key, watched: {}, pos: {}, addedAt: Date.now() });
    Object.assign(v, { kind, title: r.title, path: r.path, fixed: r.fixed, episodes: r.episodes });
    save();
    toast(`Añadido: ${r.title} (${r.episodes.length} episodios)`);
    render(true);
  } catch (e) {
    toast(e.message, 4000);
  }
}

async function openVideoSeries(key) {
  const v = S.videos[key];
  if (!v) return;
  const body = showDetail((v.kind === 'donghua' ? 'DONGHUA' : 'ANIME') + ' · ' + (v.srv ? v.path.toUpperCase() : 'VÍDEOS LOCALES'));
  LASTD = { t: 'video', key };
  const tok = ++DT;
  if (!v.fixed) {
    body.append(loading());
    try {
      const r = await Z.call('local.scanVideo', { path: v.path });
      if (tok !== DT) return;
      v.episodes = r.episodes;
      save();
    } catch (e) {
      if (tok !== DT) return;
      toast('No se pudo leer la carpeta: ' + e.message, 4000);
    }
  }
  if (tok !== DT) return;
  if (v.srv && v.srv.type === 'jellyfin') {
    body.append(loading());
    try { await refreshJellyfin(v); save(); } catch (e) { toast('No se pudo actualizar desde el servidor: ' + e.message, 4500); }
    if (tok !== DT) return;
  }
  renderVideoSeries(body, v);
}

function renderVideoSeries(body, v) {
  body.textContent = '';
  const list = h('div', { class: 'chlist' });
  const contBtn = btn('', () => {
    const i = v.episodes.findIndex(e => e.id === v.lastEp);
    const first = v.episodes.findIndex(e => !v.watched[e.id]);
    openPlayer(v, i >= 0 ? i : Math.max(0, first));
  }, 'primary');

  function paint() {
    const i = v.episodes.findIndex(e => e.id === v.lastEp);
    contBtn.textContent = i >= 0 ? '▶ CONTINUAR · ' + v.episodes[i].title : '▶ REPRODUCIR';
    contBtn.disabled = !v.episodes.length;
    list.textContent = '';
    v.episodes.forEach((ep, idx) => {
      const pos = v.pos[ep.id];
      list.append(h('div', { class: 'ch' + (v.watched[ep.id] ? ' read' : '') + (v.lastEp === ep.id ? ' cur' : '') },
        h('div', { class: 'chl', onclick: () => openPlayer(v, idx) },
          h('div', { class: 'cht', text: ep.title }),
          h('div', { class: 'chs', text: [ep.sub ? 'Subtítulos' : null, pos > 5 && !v.watched[ep.id] ? 'Visto hasta ' + fmtClock(pos) : null].filter(Boolean).join(' · ') })),
        h('button', {
          class: 'icon', text: v.watched[ep.id] ? '●' : '○', title: 'Marcar como visto / no visto',
          onclick: ev => { ev.stopPropagation(); if (v.watched[ep.id]) delete v.watched[ep.id]; else v.watched[ep.id] = 1; save(); paint(); }
        })));
    });
  }
  v.repaint = paint;

  body.append(h('div', { class: 'dbody' },
    h('div', { class: 'dside' }, h('div', { class: 'cv' }, v.cover ? h('img', { src: v.cover, alt: '' }) : h('div', { class: 'nocv', text: initials(v.title) })), contBtn,
      btn('MARCAR TODO VISTO', () => { v.episodes.forEach(e => { v.watched[e.id] = 1; }); save(); paint(); }),
      btn('QUITAR DE LA LISTA', () => {
        if (!confirm('¿Quitar esta serie de la lista? Tus archivos no se borran.')) return;
        delete S.videos[v.key];
        save();
        closeDetail();
      })),
    h('div', { class: 'dmain' },
      h('h1', { text: v.title }),
      h('div', { class: 'meta' }, h('span', { text: v.episodes.length + ' episodios' }), h('span', { text: v.path })),
      h('div', { class: 'subhead' }, h('span', { text: 'EPISODIOS' })),
      list)));
  paint();
}

function fmtClock(sec) {
  sec = Math.floor(sec);
  const hh = Math.floor(sec / 3600), m = Math.floor(sec % 3600 / 60), s = sec % 60;
  return (hh ? hh + ':' + String(m).padStart(2, '0') : m) + ':' + String(s).padStart(2, '0');
}

/* ── Reproductor ── */
let PL = null;

function openPlayer(series, idx) {
  const ep = series.episodes[idx];
  if (!ep) return;
  closePlayer(true);
  const el = $('#player');
  el.hidden = false;
  el.textContent = '';

  const video = h('video', { controls: true, autoplay: true, crossorigin: 'anonymous', preload: 'auto' });
  if (ep.sub) video.append(h('track', { kind: 'subtitles', src: media.sub(ep.sub), srclang: 'es', label: 'Subtítulos', default: true }));
  video.src = ep.url || media.file(ep.t);

  el.append(h('div', { class: 'pbar' },
    btn('✕ CERRAR', () => closePlayer()),
    h('div', { class: 'rtitle', text: `${series.title}  ·  ${ep.title}` }),
    btn('◀ ANTERIOR', () => openPlayer(series, idx - 1)),
    btn('SIGUIENTE ▶', () => openPlayer(series, idx + 1)),
    btn('⛶', () => (document.fullscreenElement ? document.exitFullscreen() : video.requestFullscreen()).catch(() => {}))), video);

  PL = { series, idx, ep, video, last: 0 };
  series.lastEp = ep.id;
  series.lastAt = Date.now();
  save();

  video.addEventListener('loadedmetadata', () => {
    const pos = series.pos[ep.id];
    if (pos > 10 && video.duration && pos < video.duration * 0.95) video.currentTime = pos;
  });
  video.addEventListener('timeupdate', () => {
    if (!PL || PL.video !== video) return;
    if (Date.now() - PL.last > 5000) { PL.last = Date.now(); persistPlayer(); }
  });
  video.addEventListener('pause', () => persistPlayer());
  video.addEventListener('ended', () => {
    series.watched[ep.id] = 1;
    delete series.pos[ep.id];
    save();
    if (S.settings.autoNext && idx + 1 < series.episodes.length) openPlayer(series, idx + 1);
  });
  video.addEventListener('error', () => {
    if (!PL || PL.video !== video) return;
    video.hidden = true;
    el.append(h('div', { class: 'perr' }, h('div', { class: 'err' },
      h('span', { text: 'No se puede reproducir este archivo aquí. Suele pasar con MKV en HEVC/H.265 o con audio AC3/DTS.' }),
      ep.t ? btn('ABRIR CON EL REPRODUCTOR DE WINDOWS', () => Z.call('open.file', { t: ep.t }).catch(e => toast(e.message))) : null)));
  });
  video.focus();
}

function persistPlayer() {
  if (!PL) return;
  const { series, ep, video } = PL;
  if (!video.duration || !isFinite(video.duration)) return;
  series.pos[ep.id] = video.currentTime;
  if (video.currentTime / video.duration > 0.9) series.watched[ep.id] = 1;
  save();
}

function closePlayer(silent) {
  if (!PL) { if (!silent) $('#player').hidden = true; return; }
  persistPlayer();
  const { video, series } = PL;
  PL = null;
  try { video.pause(); video.removeAttribute('src'); video.load(); } catch { /* nada */ }
  if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
  const el = $('#player');
  el.textContent = '';
  el.hidden = true;
  if (!silent && series.repaint) series.repaint();
}

function playerKey(ev) {
  const k = ev.key;
  if (k === 'Escape') {
    if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
    else closePlayer();
    ev.preventDefault();
  } else if ((k === 'f' || k === 'F') && PL) {
    (document.fullscreenElement ? document.exitFullscreen() : PL.video.requestFullscreen()).catch(() => {});
    ev.preventDefault();
  } else if ((k === 'n' || k === 'N') && PL) {
    openPlayer(PL.series, PL.idx + 1);
  } else if ((k === 'p' || k === 'P') && PL) {
    openPlayer(PL.series, PL.idx - 1);
  } else if (k === ' ' && PL && ev.target !== PL.video) {
    PL.video.paused ? PL.video.play() : PL.video.pause();
    ev.preventDefault();
  }
}

function episodeNumberFromLocal(ep,index){
 const t=String(ep&&ep.title||'');
 const patterns=[/(?:episodio|episode|cap[ií]tulo|cap|ep)[\s._-]*0*(\d{1,4})(?:\D|$)/i,/\bS\d{1,2}E0*(\d{1,4})\b/i,/\b0*(\d{1,4})\s*(?:v\d+)?(?:\[[^\]]*\])?$/i];
 for(const rx of patterns){const m=rx.exec(t);if(m){const n=Number(m[1]);if(n>0&&n<10000)return n;}}
 return index+1;
}
function localEpisodeCount(v){
 if(!v||!Array.isArray(v.episodes)||!v.episodes.length)return 0;
 return Math.max(...v.episodes.map(episodeNumberFromLocal));
}

/* ═══════════════ Calendario ═══════════════ */
let calMine = true;

function viewCalendar(tok) {
  const box = h('div');
  const wrap = h('div', null,
    h('div', { class: 'bar' },
      h('button', { class: 'chip' + (calMine ? ' on' : ''), text: 'MI LISTA', onclick: () => { calMine = true; render(); } }),
      h('button', { class: 'chip' + (!calMine ? ' on' : ''), text: 'TODOS LOS ESTRENOS', onclick: () => { calMine = false; render(); } }),
      h('span', { class: 'grow' }), h('span', { class: 'dim', text: 'Próximos 7 días · hora de tu PC' })),
    box);

  const ids = [...new Set(Object.values(S.anime).filter(a => a.my === 'watching' || a.my === 'planning').map(a => Number(a.anilistId || a.id)).filter(Number.isSafeInteger))];
  if (calMine && !ids.length) {
    box.append(empty('Tu lista solo contiene fichas web sin ID de AniList. Conecta AniList e importa tu lista para usar MI LISTA.', btn('VER TODOS LOS ESTRENOS', () => { calMine = false; render(); })));
    return wrap;
  }

  box.append(loading());
  (async () => {
    const from = Math.floor(Date.now() / 1000) - 3600;
    const to = from + 7 * 86400;
    const items = [];
    try {
      for (let page = 1; page <= 5; page++) {
        const r = calMine ? await al(Q_AIRING, { page, from, to, ids }) : await al(Q_AIRING_ALL, { page, from, to });
        items.push(...r.Page.airingSchedules.filter(a => a.media && !a.media.isAdult));
        if (!r.Page.pageInfo.hasNextPage) break;
      }
    } catch (e) {
      if (tok !== RT) return;
      box.textContent = '';
      box.append(errorBox(e, () => render()));
      return;
    }
    if (tok !== RT) return;
    box.textContent = '';
    if (!items.length) { box.append(empty('No hay episodios programados en los próximos 7 días.')); return; }

    const days = new Map();
    for (const a of items) {
      const d = new Date(a.airingAt * 1000);
      const key = d.toDateString();
      if (!days.has(key)) days.set(key, { date: d, list: [] });
      days.get(key).list.push(a);
    }
    const today = new Date().toDateString();
    const tomorrow = new Date(Date.now() + 86400000).toDateString();
    for (const [key, day] of days) {
      const label = key === today ? 'HOY' : key === tomorrow ? 'MAÑANA'
        : day.date.toLocaleDateString('es', { weekday: 'long', day: 'numeric', month: 'long' }).toUpperCase();
      box.append(h('div', { class: 'day' }, h('h3', { text: label }), day.list.map(a => {
        const m = a.media;
        const mine = S.anime[m.id];
        const nt = cleanTitle(alTitle(m)).toLowerCase();
        const local = Object.values(S.videos).find(v => v && v.kind === (m.countryOfOrigin === 'CN' ? 'donghua' : 'anime') && (() => { const x=cleanTitle(v.title||'').toLowerCase(); return x && (x===nt || x.includes(nt) || nt.includes(x)); })());
        const have = localEpisodeCount(local);
        const expected = a.airingAt <= Math.floor(Date.now()/1000) ? a.episode : Math.max(0,a.episode-1);
        const libText = local ? (have >= expected ? `✓ Biblioteca al día · ${have} cap.` : `⚠ Biblioteca: ${have}/${expected} · faltan ${expected-have}`) : '○ No vinculada a biblioteca local';
        const cover = m.coverImage && m.coverImage.medium ? h('img', { src: media.img(m.coverImage.medium), alt: '', loading: 'lazy' }) : h('div', { class: 'nocv', text: initials(alTitle(m)) });
        return h('div', { class: 'air', onclick: () => openAnime(m.id) },
          h('div', { class: 'tm', text: new Date(a.airingAt * 1000).toLocaleTimeString('es', { hour: '2-digit', minute: '2-digit' }) }),
          cover,
          h('div', null, h('div', { text: alTitle(m) }),
            h('div', { class: 'ep', text: `Episodio ${a.episode} · ${m.countryOfOrigin === 'CN' ? 'Donghua' : m.countryOfOrigin === 'JP' ? 'Anime' : m.countryOfOrigin}` }),
            h('div', { class: have >= expected && local ? 'mine' : 'dim', text: libText }),
            mine ? h('div', { class: 'mine', text: '✓ En tu lista' }) : null));
      })));
    }
  })();
  return wrap;
}

/* ═══════════════ Ajustes ═══════════════ */
function section(title, ...kids) {
  return h('div', { class: 'section' }, h('h3', { text: title }), h('div', { class: 'body' }, kids));
}

function check(label, value, onchange) {
  const input = h('input', { type: 'checkbox' });
  input.checked = !!value;
  input.addEventListener('change', () => onchange(input.checked, input));
  return h('label', { class: 'ck' }, input, h('span', { text: label }));
}

function ago(ts) { if (!ts) return 'nunca'; const s = Math.round((Date.now() - ts) / 1000); return s < 60 ? 'hace ' + s + ' s' : s < 3600 ? 'hace ' + Math.round(s / 60) + ' min' : 'hace ' + Math.round(s / 3600) + ' h'; }
function connectorStatusSection() {
  const list = h('div', { class: 'chlist' });
  const row = (name, kind, x) => {
    const state = x.lastFail && (!x.lastOk || x.lastFail > x.lastOk) ? '✕ FALLA' : x.lastOk ? '✓ OK' : '· SIN USAR';
    return h('div', { class: 'ch' + (state.startsWith('✕') ? ' bad' : '') },
      h('div', { class: 'chl' },
        h('div', { class: 'cht', text: name + '  ·  ' + state }),
        h('div', { class: 'chs', text: kind + '  ·  último OK: ' + ago(x.lastOk) + (x.lastFail ? '  ·  último fallo: ' + ago(x.lastFail) : '') + (x.failures ? '  ·  fallos seguidos: ' + x.failures : '') }),
        x.error && state.startsWith('✕') ? h('div', { class: 'chs err', text: 'Error: ' + String(x.error).slice(0, 220) }) : null));
  };
  const paint = () => {
    list.textContent = '';
    list.append(h('div', { class: 'subhead' }, h('span', { text: 'MANGA / MANHWA' })));
    for (const c of CONNECTORS.values()) {
      if (!c.types || !c.types.includes('manga') || c.kind === 'native-api' || c.kind === 'video-pending') continue;
      list.append(row(c.name, c.kind, c.health()));
    }
    list.append(h('div', { class: 'subhead' }, h('span', { text: 'CATÁLOGO DE ANIME / DONGHUA' })));
    for (const n of ['MyAnimeList · Jikan (API)', 'MyAnimeList · web']) { const x = ANIME_HEALTH.get(n) || {}; list.append(row(n, n.includes('Jikan') ? 'principal' : 'respaldo', x)); }
    list.append(h('div', { class: 'subhead' }, h('span', { text: 'ANIME / DONGHUA (BÚSQUEDA DE COINCIDENCIAS)' })));
    for (const r of Object.values(PROVIDER_RULES)) {
      const x = ANIME_HEALTH.get(r.name) || {};
      list.append(row(r.name, r.kind + (r.official ? ' · oficial' : ''), { lastOk: x.lastOk, lastFail: x.lastFail, error: x.error }));
    }
  };
  paint();
  const copy = () => {
    const lines = ['Zhaitos · estado de conectores · ' + new Date().toLocaleString('es')];
    for (const c of CONNECTORS.values()) { const x = c.health(); if (x.lastOk || x.lastFail) lines.push(`${c.name}: ${x.error ? 'FALLA · ' + x.error : 'OK'} · último OK ${ago(x.lastOk)}`); }
    for (const [n, x] of ANIME_HEALTH) lines.push(`${n}: ${x.ok ? 'OK' : 'FALLA · ' + x.error} · último OK ${ago(x.lastOk)}`);
    navigator.clipboard.writeText(lines.join('\n')).then(() => toast('Estado copiado: pégalo en el chat'), () => toast('No se pudo copiar'));
  };
  return section('ESTADO DE CONECTORES',
    h('div', { class: 'dim', text: 'Se actualiza con el uso en esta sesión. Si una fuente falla, pulsa COPIAR y pega el texto en el chat de soporte.' }),
    h('div', { class: 'bar', style: 'margin:0' }, btn('ACTUALIZAR', paint), btn('COPIAR ESTADO', copy), btn('DIAGNÓSTICO DE LA ÚLTIMA OBRA (MANGA)', async () => { toast('Guardando diagnóstico de ' + (LAST_WORK ? LAST_WORK.title : 'la obra') + '...', 6000); try { await saveWorkDiagnostic(); toast('Diagnóstico guardado. Se abrió la carpeta.', 6000); } catch (e) { toast(String(e.message || e), 6000); } }), btn('GUARDAR DIAGNÓSTICO DE ANIME', async () => { toast('Guardando diagnóstico... (puede tardar 1 min)', 6000); try { const r = await saveCatalogDiagnostics(); toast('Diagnóstico guardado: ' + r.n + ' páginas. Se abrió la carpeta.', 6000); } catch (e) { toast('No se pudo guardar: ' + (e.message || e), 6000); } }), btn('VACIAR CACHÉ DE FUENTES', () => { ConnectorHub.clear(); PMATCH.clear(); CAT_CACHE.clear(); JK.downUntil = 0; toast('Caché de fuentes vaciada'); })),
    list);
}

function sitesSection() {
  const list = h('div', { class: 'chlist' });
  const paint = () => {
    list.textContent = '';
    renderSitesBar();
    if (!S.settings.sites.length) {
      list.append(h('div', { class: 'loading', text: 'AÚN NO HAS AÑADIDO SITIOS' }));
      return;
    }
    S.settings.sites.forEach((st, i) => list.append(h('div', { class: 'ch' },
      h('div', { class: 'chl', onclick: () => openSame(siteHome(st)) },
        h('div', { class: 'cht', text: st.name }),
        h('div', { class: 'chs', text: st.types.map(t => t.toUpperCase()).join(' · ') + '  ·  ' + st.url })),
      h('button', { class: 'icon', title: 'Subir', text: '↑', onclick: ev => { ev.stopPropagation(); if (i) { S.settings.sites.splice(i - 1, 0, S.settings.sites.splice(i, 1)[0]); save(); paint(); } } }),
      h('button', { class: 'icon', title: 'Quitar', text: '✕', onclick: ev => { ev.stopPropagation(); const gone = S.settings.sites.splice(i, 1)[0]; if (gone && DEFAULT.settings.sites.some(d => d.id === gone.id)) { if (!Array.isArray(S.settings.removedDefaults)) S.settings.removedDefaults = []; if (!S.settings.removedDefaults.includes(gone.id)) S.settings.removedDefaults.push(gone.id); } save(); paint(); } }))));
  };

  const name = h('input', { class: 'inp', placeholder: 'Nombre (p. ej. Mi web)', style: 'width:180px' });
  const url = h('input', { class: 'inp', placeholder: 'https://sitio.com/buscar?q={q}', style: 'flex:1;min-width:260px' });
  const types = {};
  const typeBox = h('div', { class: 'bar', style: 'margin:0' }, [['manga', 'MANGA / MANHWA'], ['anime', 'ANIME'], ['donghua', 'DONGHUA']].map(([id, label]) => {
    const c = h('input', { type: 'checkbox' });
    types[id] = c;
    return h('label', { class: 'ck' }, c, h('span', { text: label }));
  }));
  const add = () => {
    const n = name.value.trim();
    const u = url.value.trim();
    const t = Object.keys(types).filter(k => types[k].checked);
    if (!n) { toast('Ponle un nombre'); return; }
    if (!validSiteUrl(u)) { toast('La dirección debe empezar por http:// o https://'); return; }
    if (!t.length) { toast('Marca para qué sección es (manga, anime o donghua)'); return; }
    S.settings.sites.push({ id: Date.now().toString(36), name: n.slice(0, 40), url: u, types: t });
    save();
    name.value = url.value = '';
    Object.values(types).forEach(c => { c.checked = false; });
    paint();
    toast('Sitio añadido');
  };

  paint();
  return section('MIS SITIOS',
    h('div', { class: 'dim', text: 'Añade las webs que usas. Cada sitio aparece como botón en la barra MIS SITIOS, arriba, y en la ficha de cada serie. Escribe {q} donde va el nombre de la serie para que busque directamente; sin {q} se abre la página principal.' }),
    h('div', { class: 'bar', style: 'margin:0' }, name, url, btn('AÑADIR', add, 'primary')),
    typeBox,
    list,
    h('div', { class: 'bar', style: 'margin:0' }, btn('RESTAURAR SITIOS PREDETERMINADOS', () => { const n = restoreDefaultSites(); paint(); toast(n ? 'Se añadieron ' + n + ' sitios predeterminados' : 'Ya tenías todos los sitios predeterminados'); })),
    h('div', { class: 'dim', style: 'font-size:11px', text: 'Los sitios se abren en esta misma pestaña; con Atrás (Alt+←) vuelves a la Biblioteca. Zhaitos Biblioteca no lee ni descarga contenido de ellos; el progreso lo llevas tú con el contador o «marcar como leído».' }));
}

function anilistSettingsSection() {
  const box = h('div', { class: 'stack' });
  const client = h('input', { type: 'text', value: S.settings.anilistClientId || '', placeholder: 'Client ID de AniList', style: 'min-width:260px' });
  const token = h('input', { type: 'password', placeholder: 'Pega aquí el token OAuth', autocomplete: 'off', style: 'min-width:320px' });
  const status = h('div', { class: 'dim', text: 'Comprobando conexión…' });
  const connect = btn('ABRIR AUTORIZACIÓN', () => {
    const id = String(client.value || '').trim();
    if (!/^\d+$/.test(id)) { toast('Escribe primero el Client ID numérico de tu aplicación AniList'); return; }
    S.settings.anilistClientId = id; save();
    openUrl('https://anilist.co/api/v2/oauth/authorize?client_id=' + encodeURIComponent(id) + '&response_type=token');
    toast('Autoriza en AniList y pega aquí el access_token devuelto por tu URL de redirección.', 7000);
  });
  const saveToken = btn('CONECTAR TOKEN', async () => {
    try {
      const v = String(token.value || '').trim().replace(/^Bearer\s+/i, '');
      const r = await Z.call('anilist.token.save', { token: v });
      token.value = ''; status.textContent = 'Conectado como ' + r.Viewer.name; status.className = 'oktxt';
      toast('AniList conectado de forma segura');
    } catch (e) { toast(e.message, 6000); }
  }, 'primary');
  const sync = btn('IMPORTAR MI LISTA', async () => {
    try {
      const v = await Z.call('anilist.graphql', { query: Q_VIEWER, variables: {} });
      const r = await Z.call('anilist.graphql', { query: Q_MYLIST, variables: { userId: v.Viewer.id } });
      const map = { CURRENT:'watching', PLANNING:'planning', PAUSED:'paused', COMPLETED:'completed', DROPPED:'dropped', REPEATING:'watching' };
      let n=0;
      for (const list of (r.MediaListCollection.lists || [])) for (const e of (list.entries || [])) {
        const m=e.media, key=String(m.id), old=S.anime[key]||{};
        S.anime[key]=Object.assign(old,{id:m.id,title:alTitle(m),cover:m.coverImage&&m.coverImage.large,my:map[e.status]||'planning',progress:e.progress||0,score:e.score||0,kind:kindOf(m),anilist:true}); n++;
      }
      save(); toast('Lista de AniList importada: '+n+' series');
    } catch(e) { toast(e.message, 7000); }
  });
  const disconnect = btn('DESCONECTAR', async () => { await Z.call('anilist.disconnect'); status.textContent='No conectado'; toast('AniList desconectado'); });
  client.addEventListener('change',()=>{S.settings.anilistClientId=String(client.value||'').trim();save();});
  Z.call('anilist.graphql',{query:Q_VIEWER,variables:{}}).then(r=>{status.textContent='Conectado como '+r.Viewer.name;status.className='oktxt';}).catch(()=>{status.textContent='No conectado · el calendario público seguirá funcionando';});
  box.append(status, h('div',{class:'dim',text:'OAuth seguro: Zhaitos nunca solicita ni guarda tu contraseña. El token queda cifrado con DPAPI para tu usuario de Windows.'}),
    h('div',{class:'bar',style:'margin:0'},client,connect), h('div',{class:'bar',style:'margin:0'},token,saveToken),
    h('div',{class:'bar',style:'margin:0'},sync,disconnect));
  return section('CUENTA ANILIST', box);
}

function viewSettings() {
  const s = S.settings;
  const langs = [['es-la', 'Español (Latinoamérica)'], ['es', 'Español (España)'], ['en', 'English'], ['pt-br', 'Português (Brasil)']];
  const info = h('div', { class: 'dim', text: 'Cargando...' });
  Z.call('app.info').then(i => { info.textContent = `Versión ${i.version} · Datos cifrados con tu cuenta de Windows en: ${i.data}`; })
    .catch(() => { info.textContent = ''; });

  const mode = select([['paged', 'Página a página'], ['double', 'Doble página'], ['vertical', 'Vertical (webtoon)']], s.mode);
  mode.addEventListener('change', () => { s.mode = mode.value; save(); });
  const dir = select([['rtl', 'Derecha a izquierda (manga)'], ['ltr', 'Izquierda a derecha (cómic, manhwa)']], s.dir);
  dir.addEventListener('change', () => { s.dir = dir.value; save(); });
  const fit = select([['height', 'Ajustar a la pantalla'], ['width', 'Ajustar al ancho'], ['original', 'Tamaño original']], s.fit);
  fit.addEventListener('change', () => { s.fit = fit.value; save(); });

  return h('div', { style: 'max-width:820px' },
    section('IDIOMAS DE MANGA (MANGADEX)',
      langs.map(([code, label]) => check(label, s.langs.includes(code), (on, input) => {
        const set = new Set(s.langs);
        if (on) set.add(code); else set.delete(code);
        if (!set.size) { input.checked = true; toast('Debe quedar al menos un idioma'); return; }
        s.langs = langs.map(x => x[0]).filter(c => set.has(c));
        EX.manga = null;
        save();
      }))),
    anilistSettingsSection(),
    section('LECTOR',
      h('div', { class: 'bar', style: 'margin:0' }, h('span', { class: 'dim', text: 'Modo:' }), mode, h('span', { class: 'dim', text: 'Dirección:' }), dir, h('span', { class: 'dim', text: 'Ajuste:' }), fit),
      check('Ahorro de datos (imágenes comprimidas de MangaDex)', s.dataSaver, on => { s.dataSaver = on; save(); }),
      check('Ocultar capítulos que solo están en la web oficial', s.hideExternal, on => { s.hideExternal = on; save(); }),
      check('Mostrar una sola versión por capítulo (la de tu idioma preferido)', s.oneVersion, on => { s.oneVersion = on; save(); }),
      h('div', { class: 'dim', text: 'Teclas: ← → pasar página · Espacio siguiente · M modo · D dirección · A ajuste · F pantalla completa · Esc salir' })),
    section('REPRODUCTOR',
      check('Pasar al siguiente episodio automáticamente', s.autoNext, on => { s.autoNext = on; save(); }),
      h('div', { class: 'dim', text: 'Teclas: Espacio pausa · F pantalla completa · N siguiente · P anterior · Esc salir' })),
    section('DATOS',
      h('div', { class: 'bar', style: 'margin:0' },
        btn('BUSCAR ACTUALIZACIONES AHORA', () => checkUpdates(true)),
        btn('VACIAR CACHÉ DE PORTADAS', async () => {
          try { const n = await Z.call('cache.clear'); toast(`Caché vaciada (${(n / 1048576).toFixed(1)} MB)`); } catch (e) { toast(e.message); }
        })),
      info),
    sitesSection(),
    connectorStatusSection(),
    serversSection(),
    rulesSection(),
    section('FUENTES',
      h('div', { text: 'Manga: MangaDex (API pública oficial) y tus archivos. Los capítulos con licencia se abren en su web oficial (↗).' }),
      h('div', { text: 'Anime y calendario: AniList GraphQL. MyAnimeList/Jikan queda como respaldo del catálogo. «Dónde verlo» enlaza solo a plataformas oficiales.' }),
      h('div', { text: 'Servidores propios: Komga, Jellyfin y catálogos OPDS (Kavita, Calibre-Web...).' }),
      h('div', { class: 'dim', text: 'Zhaitos Biblioteca no extrae contenido de sitios no autorizados. Las reglas de detección solo leen el título y el número de la página que tú abres.' })));
}

/* ═══════════════ Actualizaciones ═══════════════ */
let updating = false;

async function checkUpdates(manual) {
  if (updating) { if (manual) toast('Ya se están buscando actualizaciones...'); return; }
  updating = true;
  if (manual) toast('Buscando actualizaciones...');
  let found = 0;
  try {
    for (const e of Object.values(S.manga).filter(x => x.inLib && x.src === 'md')) {
      try {
        const r = await mdGet(`/manga/${e.id}/feed`, { limit: 1, translatedLanguage: S.settings.langs });
        if (e.total != null && r.total > e.total) {
          e.newCount = (e.newCount || 0) + (r.total - e.total);
          found += r.total - e.total;
        }
        e.total = r.total;
      } catch { /* se reintenta la próxima vez */ }
      await sleep(250);
    }

    const ids = Object.keys(S.anime).map(Number).filter(Boolean);
    for (let i = 0; i < ids.length; i += 50) {
      try {
        const r = await al(Q_IDS, { ids: ids.slice(i, i + 50) });
        for (const m of r.Page.media) if (S.anime[m.id]) syncAnime(S.anime[m.id], m);
      } catch { /* sin conexión o límite */ }
    }
    save();
    if ($('#detail').hidden && $('#reader').hidden && $('#player').hidden) render(true);
    if (manual || found) toast(found ? `${found} capítulos nuevos en tu biblioteca` : 'Todo al día');
  } finally {
    updating = false;
  }
}

/* ═══════════════ Detección de progreso desde tus sitios ═══════════════ */
const norm = s => (s || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/[^a-z0-9]+/g, ' ').trim();

function sameTitle(a, b) {
  a = norm(a); b = norm(b);
  if (!a || !b) return false;
  if (a === b) return true;
  const short = a.length < b.length ? a : b;
  const long = a.length < b.length ? b : a;
  return short.length >= 5 && long.includes(short);
}

/** Aplica a tu biblioteca las detecciones confirmadas. Las que no encuentran serie se quedan pendientes. */
function applyDetections(announce) {
  if (!Array.isArray(S.detected) || !S.detected.length) return 0;
  const keep = [];
  let done = 0;
  for (const d of S.detected) {
    const n = parseFloat(d.number);
    let hit = false;
    if (d.kind === 'manga') {
      const e = Object.values(S.manga).find(x => x.inLib && sameTitle(x.title, d.title));
      if (e) {
        e.extLast = Math.max(e.extLast || 0, n);
        e.lastUrl = d.url;
        e.lastAt = Date.now();
        hit = true;
      }
    } else {
      const e = Object.values(S.anime).find(x => sameTitle(x.title, d.title));
      if (e) {
        const ep = Math.floor(n);
        const max = e.episodes || 99999;
        if (ep > (e.progress || 0)) e.progress = Math.min(ep, max);
        if (e.my === 'planning') e.my = 'watching';
        e.lastUrl = d.url;
        e.updatedAt = Date.now();
        hit = true;
      }
    }
    if (hit) { done++; if (announce) toast(`Progreso guardado: ${d.title} · ${d.kind === 'manga' ? 'cap.' : 'ep.'} ${d.number}`, 3500); }
    else keep.push(d);
  }
  if (done || keep.length !== S.detected.length) { S.detected = keep; save(); }
  return done;
}

async function pullDetections() {
  let list;
  try { list = await Z.call('det.take'); } catch { return; }
  if (!Array.isArray(list) || !list.length) return;
  S.detected = (S.detected || []).concat(list).slice(-80);
  save();
  applyDetections(true);
  if ($('#detail').hidden && $('#reader').hidden && $('#player').hidden) render(true);
}

Z.on('det', () => { pullDetections(); });

function detectedBox(kind) {
  const list = (S.detected || []).filter(d => (kind === 'manga' ? d.kind === 'manga' : d.kind !== 'manga' && d.kind === kind));
  if (!list.length) return null;
  return h('div', { class: 'section' },
    h('h3', { text: 'DETECTADO EN TUS SITIOS · SIN SERIE ASOCIADA' }),
    h('div', { class: 'body' },
      h('div', { class: 'dim', text: 'Añade la serie a tu biblioteca y el progreso se aplicará solo.' }),
      list.map(d => h('div', { class: 'bar', style: 'margin:0' },
        h('span', { text: `${d.title} · ${d.kind === 'manga' ? 'cap.' : 'ep.'} ${d.number}` }),
        h('span', { class: 'dim', text: d.site || '' }), h('span', { class: 'grow' }),
        btn('BUSCAR', () => {
          if (kind === 'manga') EX.manga = { q: d.title, sort: 'followedCount', items: [], offset: 0, total: null };
          else EX[kind] = { q: d.title, sort: 'TRENDING_DESC', items: [], page: 1, more: true };
          go(kind, 'explore');
        }),
        btn('✕', () => { S.detected = S.detected.filter(x => x !== d); save(); render(true); })))));
}

/* ═══════════════ Servidores propios (Komga · Jellyfin · OPDS) ═══════════════ */
const SRV_NAME = { komga: 'Komga', jellyfin: 'Jellyfin', opds: 'OPDS' };
const SB = {};

async function srvJson(id, path) {
  const r = await Z.call('srv.get', { id, path });
  if (r.status === 401 || r.status === 403) throw new Error('El servidor rechazó el usuario o la clave');
  if (r.status >= 400) throw new Error('El servidor respondió con el error ' + r.status);
  try { return JSON.parse(r.body); } catch { throw new Error('Respuesta no válida del servidor'); }
}

function srvPagesFn(meta) {
  const sid = meta.srv.id;
  return async c => {
    if (meta.srv.type === 'komga') return { urls: Array.from({ length: c.pages || 0 }, (_, i) => media.srv(sid, `/api/v1/books/${c.id}/pages/${i + 1}`)) };
    return { urls: Array.from({ length: c.pages || 0 }, (_, i) => media.srv(sid, c.tpl.replace('{pageNumber}', String(i)))) };
  };
}

function viewServers(kind, tok) {
  const types = kind === 'manga' ? ['komga', 'opds'] : ['jellyfin'];
  const box = h('div', null, loading());
  (async () => {
    let servers;
    try { servers = (await Z.call('srv.list')).filter(s => types.includes(s.type)); }
    catch (e) { if (tok === RT) { box.textContent = ''; box.append(errorBox(e, () => render())); } return; }
    if (tok !== RT) return;
    box.textContent = '';

    if (!servers.length) {
      box.append(empty(kind === 'manga'
        ? 'No tienes servidores de manga. Añade tu Komga, o un catálogo OPDS (Kavita, Komga, Calibre-Web...).'
        : 'No tienes servidores de vídeo. Añade tu Jellyfin.',
      btn('AÑADIR SERVIDOR', () => go('settings'), 'primary')));
    } else {
      const cur = servers.find(s => s.id === SB['sel_' + kind]) || servers[0];
      SB['sel_' + kind] = cur.id;
      const chips = h('div', { class: 'chips' }, servers.map(s => h('button', {
        class: 'chip' + (s.id === cur.id ? ' on' : ''), text: `${s.name} · ${SRV_NAME[s.type]}`,
        onclick: () => { SB['sel_' + kind] = s.id; render(); }
      })));
      const area = h('div');
      box.append(chips, area);
      if (cur.type === 'komga') browseKomga(cur, area, tok);
      else if (cur.type === 'jellyfin') browseJellyfin(cur, kind, area, tok);
      else browseOpds(cur, area, tok);
    }

    if (kind !== 'manga') {
      const saved = Object.values(S.videos).filter(v => v.srv && v.kind === kind);
      if (saved.length) box.append(h('div', { class: 'subhead' }, h('span', { text: 'DE TUS SERVIDORES · EN TU BIBLIOTECA' })),
        h('div', { class: 'grid' }, saved.map(v => card({ cover: v.cover, title: v.title, sub: `${v.episodes.filter(e => v.watched[e.id]).length}/${v.episodes.length} vistos`, onclick: () => openVideoSeries(v.key) }))));
    }
  })();
  return box;
}

/* ── Komga ── */
function browseKomga(srv, box, tok) {
  const st = SB[srv.id] || (SB[srv.id] = { q: '', items: [], page: 0, last: false });
  const q = h('input', { class: 'inp wide', type: 'search', placeholder: 'Buscar en ' + srv.name + '...', value: st.q });
  const grid = h('div', { class: 'grid' });
  const status = h('div', { class: 'center dim' });
  const more = btn('CARGAR MÁS', () => load(false));
  more.hidden = true;

  const add = s => grid.append(card({
    cover: media.srv(srv.id, `/api/v1/series/${s.id}/thumbnail`), title: (s.metadata && s.metadata.title) || s.name,
    sub: (s.booksCount || 0) + ' libros', mark: S.manga[`srv:${srv.id}:${s.id}`] && S.manga[`srv:${srv.id}:${s.id}`].inLib ? '✓' : '',
    onclick: () => openKomgaSeries(srv, s)
  }));

  async function load(reset) {
    if (reset) { st.items = []; st.page = 0; st.last = false; grid.textContent = ''; }
    more.hidden = true;
    status.textContent = 'Cargando...';
    try {
      const r = await srvJson(srv.id, `/api/v1/series?page=${st.page}&size=40&sort=metadata.titleSort,asc` + (st.q ? '&search=' + encodeURIComponent(st.q) : ''));
      if (tok !== RT) return;
      st.page++;
      st.last = !!r.last;
      st.items.push(...(r.content || []));
      (r.content || []).forEach(add);
      status.textContent = st.items.length ? '' : 'Sin resultados.';
      more.hidden = st.last;
    } catch (e) {
      if (tok !== RT) return;
      status.textContent = '';
      status.append(errorBox(e, () => load(false)));
    }
  }

  const run = () => { st.q = q.value.trim(); load(true); };
  q.addEventListener('keydown', ev => { if (ev.key === 'Enter') run(); });
  box.append(h('div', { class: 'bar' }, q, btn('BUSCAR', run, 'primary')), grid, status, h('div', { class: 'center' }, more));
  if (st.items.length) { st.items.forEach(add); more.hidden = st.last; } else load(true);
}

const KOMGA_STATUS = { ENDED: 'Finalizado', ONGOING: 'En publicación', ABANDONED: 'Abandonado', HIATUS: 'En pausa' };

async function openKomgaSeries(srv, s) {
  const key = `srv:${srv.id}:${s.id}`;
  const body = showDetail('MANGA · ' + srv.name.toUpperCase());
  const tok = ++DT;
  body.append(loading());
  try {
    const [r, info] = await Promise.all([
      srvJson(srv.id, `/api/v1/series/${s.id}/books?size=2000&sort=metadata.numberSort,asc`),
      s.metadata ? Promise.resolve(s) : srvJson(srv.id, `/api/v1/series/${s.id}`).catch(() => s)
    ]);
    if (tok !== DT) return;
    const md = info.metadata || {};
    const chapters = (r.content || []).map((b, i) => ({
      id: b.id, num: String((b.metadata && b.metadata.number) || b.number || i + 1),
      title: (b.metadata && b.metadata.title) || b.name || '', pages: b.media && b.media.pagesCount
    }));
    const meta = { key, src: 'srv', srv: { id: srv.id, type: 'komga', ref: s.id }, title: md.title || info.name || s.name, cover: media.srv(srv.id, `/api/v1/series/${s.id}/thumbnail`) };
    const e = S.manga[key];
    if (e) { e.title = meta.title; e.cover = meta.cover; save(); }
    renderMangaDetail(body, meta, {
      desc: stripHtml(md.summary || ''), tags: md.genres || [],
      info: [KOMGA_STATUS[md.status], chapters.length + ' libros', srv.name].filter(Boolean), link: null
    }, chapters);
  } catch (err) {
    if (tok !== DT) return;
    body.textContent = '';
    body.append(h('div', { style: 'padding:16px' }, errorBox(err, () => openKomgaSeries(srv, s))));
  }
}

/* ── OPDS ── */
function browseOpds(srv, box, tok) {
  const st = SB[srv.id] || (SB[srv.id] = { stack: [] });
  const body = h('div');
  box.append(body);

  async function show(url, push) {
    body.textContent = '';
    body.append(loading());
    try {
      const feed = await Z.call('srv.opds', { id: srv.id, url: url || '' });
      if (tok !== RT) return;
      if (feed.entries.some(e => e.pse)) {
        // Es una serie (sus elementos se leen por streaming de páginas): se abre su ficha.
        openOpdsSeries(srv, feed);
        if (st.lastFeed) paint(st.lastFeed);
        else { body.textContent = ''; body.append(empty('Este catálogo es una sola serie.', btn('ABRIR', () => openOpdsSeries(srv, feed), 'primary'))); }
        return;
      }
      if (push) st.stack.push(feed.url);
      if (!st.stack.length) st.stack.push(feed.url);
      paint(feed);
    } catch (e) {
      if (tok !== RT) return;
      body.textContent = '';
      body.append(errorBox(e, () => show(url, push)));
    }
  }

  function paint(feed) {
    st.lastFeed = feed;
    body.textContent = '';
    const bar = h('div', { class: 'bar' });
    if (st.stack.length > 1) bar.append(btn('← ATRÁS', () => { st.stack.pop(); show(st.stack[st.stack.length - 1], false); }));
    bar.append(h('span', { class: 'dim', text: feed.title || srv.name }));
    if (feed.search) {
      const q = h('input', { class: 'inp', type: 'search', placeholder: 'Buscar...' });
      q.addEventListener('keydown', ev => { if (ev.key === 'Enter' && q.value.trim()) show(feed.search.replace('{searchTerms}', encodeURIComponent(q.value.trim())), true); });
      bar.append(h('span', { class: 'grow' }), q);
    }
    const grid = h('div', { class: 'grid' });
    const add = list => list.forEach(e => grid.append(card({
      cover: e.cover ? media.srv(srv.id, e.cover) : '', title: e.title, sub: e.summary ? e.summary.slice(0, 60) : (e.acq ? 'Solo descarga (sin streaming)' : ''),
      onclick: () => (e.nav ? show(e.nav, true) : toast('Este elemento no ofrece lectura por streaming de páginas (OPDS-PSE).', 4500))
    })));
    add(feed.entries);
    body.append(bar, feed.entries.length ? grid : empty('Esta carpeta está vacía.'));
    if (feed.next) {
      let next = feed.next;
      const more = btn('CARGAR MÁS', async () => {
        more.disabled = true;
        try {
          const f = await Z.call('srv.opds', { id: srv.id, url: next });
          add(f.entries);
          next = f.next;
          if (!next) more.remove(); else more.disabled = false;
        } catch (e) { toast(e.message); more.disabled = false; }
      });
      body.append(h('div', { class: 'center' }, more));
    }
  }

  show(st.stack.length ? st.stack[st.stack.length - 1] : null, false);
}

async function openOpdsSeries(srv, feed) {
  const body = showDetail('MANGA · ' + srv.name.toUpperCase());
  const tok = ++DT;
  body.append(loading());
  try {
    if (feed.__reload) feed = await Z.call('srv.opds', { id: srv.id, url: feed.url });
    let entries = feed.entries.filter(e => e.pse);
    let next = feed.next;
    for (let guard = 0; next && guard < 20; guard++) {
      const f = await Z.call('srv.opds', { id: srv.id, url: next });
      entries = entries.concat(f.entries.filter(e => e.pse));
      next = f.next;
    }
    if (tok !== DT) return;
    const chapters = entries.map((e, i) => ({ id: e.id || String(i), num: String(i + 1), title: e.title, pages: e.pse.count, tpl: e.pse.tpl }));
    const first = entries.find(e => e.cover);
    const meta = {
      key: `srv:${srv.id}:o:${feed.url}`, src: 'srv', srv: { id: srv.id, type: 'opds', ref: feed.url },
      title: feed.title || srv.name, cover: first ? media.srv(srv.id, first.cover) : ''
    };
    const e = S.manga[meta.key];
    if (e) { e.title = meta.title; e.cover = meta.cover; save(); }
    renderMangaDetail(body, meta, { desc: '', tags: [], info: [chapters.length + ' libros', srv.name], link: null }, chapters);
  } catch (err) {
    if (tok !== DT) return;
    body.textContent = '';
    body.append(h('div', { style: 'padding:16px' }, errorBox(err, () => openOpdsSeries(srv, feed))));
  }
}

async function openSrvManga(e) {
  try {
    const srv = (await Z.call('srv.list')).find(s => s.id === e.srv.id);
    if (!srv) { toast('El servidor ya no está configurado: revisa AJUSTES → SERVIDORES', 4500); return; }
    if (e.srv.type === 'komga') openKomgaSeries(srv, { id: e.srv.ref, name: e.title });
    else openOpdsSeries(srv, { url: e.srv.ref, title: e.title, entries: [], next: null, __reload: true });
  } catch (err) { toast(err.message); }
}

/* ── Jellyfin ── */
function browseJellyfin(srv, kind, box, tok) {
  const st = SB[srv.id] || (SB[srv.id] = { q: '', items: [], total: null });
  const q = h('input', { class: 'inp wide', type: 'search', placeholder: 'Buscar en ' + srv.name + '...', value: st.q });
  const grid = h('div', { class: 'grid' });
  const status = h('div', { class: 'center dim' });
  const more = btn('CARGAR MÁS', () => load(false));
  more.hidden = true;

  const add = it => grid.append(card({
    cover: media.srv(srv.id, `/Items/${it.Id}/Images/Primary?maxHeight=450`), title: it.Name,
    sub: [it.ProductionYear, it.ChildCount ? it.ChildCount + ' temp.' : null].filter(Boolean).join(' · '),
    onclick: () => openJellyfinSeries(srv, it, kind)
  }));

  async function load(reset) {
    if (reset) { st.items = []; st.total = null; grid.textContent = ''; }
    more.hidden = true;
    status.textContent = 'Cargando...';
    const p = new URLSearchParams({ IncludeItemTypes: 'Series', Recursive: 'true', SortBy: 'SortName', SortOrder: 'Ascending', Fields: 'Overview,ProductionYear', Limit: '40', StartIndex: String(st.items.length) });
    if (st.q) p.set('SearchTerm', st.q);
    try {
      const r = await srvJson(srv.id, '/Items?' + p.toString());
      if (tok !== RT) return;
      st.total = r.TotalRecordCount;
      st.items.push(...(r.Items || []));
      (r.Items || []).forEach(add);
      status.textContent = st.items.length ? '' : 'Sin resultados.';
      more.hidden = st.items.length >= st.total;
    } catch (e) {
      if (tok !== RT) return;
      status.textContent = '';
      status.append(errorBox(e, () => load(false)));
    }
  }

  const run = () => { st.q = q.value.trim(); load(true); };
  q.addEventListener('keydown', ev => { if (ev.key === 'Enter') run(); });
  box.append(h('div', { class: 'bar' }, q, btn('BUSCAR', run, 'primary'), h('span', { class: 'grow' }),
    h('span', { class: 'dim', text: 'Se reproduce el archivo original: MP4/H.264 siempre; MKV según códecs.' })), grid, status, h('div', { class: 'center' }, more));
  if (st.items.length) { st.items.forEach(add); more.hidden = st.items.length >= st.total; } else load(true);
}

async function refreshJellyfin(v) {
  const r = await srvJson(v.srv.id, `/Shows/${v.srv.ref}/Episodes?Fields=Overview&Limit=2000`);
  v.episodes = (r.Items || []).map(ep => ({
    id: ep.Id,
    url: media.srv(v.srv.id, `/Videos/${ep.Id}/stream?static=true&MediaSourceId=${ep.Id}`),
    title: `${ep.ParentIndexNumber != null ? 'T' + ep.ParentIndexNumber + ' ' : ''}E${ep.IndexNumber != null ? ep.IndexNumber : '?'} · ${ep.Name}`
  }));
}

function openJellyfinSeries(srv, it, kind) {
  const key = `jf:${srv.id}:${it.Id}`;
  const v = S.videos[key] || (S.videos[key] = { key, watched: {}, pos: {}, addedAt: Date.now(), episodes: [] });
  Object.assign(v, { kind, title: it.Name, path: srv.name, fixed: true, srv: { id: srv.id, type: 'jellyfin', ref: it.Id }, cover: media.srv(srv.id, `/Items/${it.Id}/Images/Primary?maxHeight=450`) });
  save();
  openVideoSeries(key);
}

/* ── Formulario de servidores (AJUSTES) ── */
function serversSection() {
  const list = h('div', { class: 'chlist' });
  const paint = async () => {
    list.textContent = '';
    let servers = [];
    try { servers = await Z.call('srv.list'); } catch (e) { list.append(errorBox(e)); return; }
    if (!servers.length) { list.append(h('div', { class: 'loading', text: 'AÚN NO HAS AÑADIDO SERVIDORES' })); return; }
    servers.forEach(s => list.append(h('div', { class: 'ch' },
      h('div', { class: 'chl' }, h('div', { class: 'cht', text: `${s.name} · ${SRV_NAME[s.type]}` }),
        h('div', { class: 'chs', text: s.baseUrl + (s.user ? '  ·  usuario ' + s.user : '') + (s.hasSecret ? '  ·  clave guardada (cifrada)' : '') })),
      h('button', { class: 'icon', text: 'PROBAR', onclick: async () => { try { toast(await Z.call('srv.test', { id: s.id }), 4000); } catch (e) { toast(e.message, 4500); } } }),
      h('button', { class: 'icon', text: '✕', title: 'Quitar', onclick: async () => {
        if (!confirm('¿Quitar este servidor? Tu progreso guardado se conserva.')) return;
        await Z.call('srv.delete', { id: s.id }).catch(e => toast(e.message));
        paint();
      } }))));
  };

  const name = h('input', { class: 'inp', placeholder: 'Nombre (p. ej. Mi Komga)', style: 'width:180px' });
  const type = select([['komga', 'Komga (manga y cómics)'], ['opds', 'Catálogo OPDS (Kavita, Calibre-Web...)'], ['jellyfin', 'Jellyfin (anime y vídeo)']], 'komga');
  const url = h('input', { class: 'inp', placeholder: 'http://192.168.1.10:25600', style: 'flex:1;min-width:240px' });
  const user = h('input', { class: 'inp', placeholder: 'Usuario (opcional)', style: 'width:160px', autocomplete: 'off' });
  const secret = h('input', { class: 'inp', type: 'password', placeholder: 'Contraseña o clave API', style: 'width:200px', autocomplete: 'new-password' });
  const hint = h('div', { class: 'dim', style: 'font-size:11px' });
  const hints = {
    komga: 'Komga: usuario y contraseña, o solo una clave API (en su configuración).',
    opds: 'OPDS: pega la dirección del catálogo. Kavita la incluye con tu clave API en la propia dirección. Para leer necesita OPDS-PSE (streaming de páginas).',
    jellyfin: 'Jellyfin: crea una clave API en Panel de control → Claves API y pégala en «Contraseña o clave API».'
  };
  const setHint = () => { hint.textContent = hints[type.value]; user.hidden = type.value === 'jellyfin'; };
  type.addEventListener('change', setHint);
  setHint();

  const add = async () => {
    try {
      await Z.call('srv.save', { name: name.value, type: type.value, baseUrl: url.value, user: user.value, secret: secret.value });
      name.value = url.value = user.value = secret.value = '';
      toast('Servidor guardado (la clave queda cifrada)');
      paint();
    } catch (e) { toast(e.message, 4500); }
  };

  paint();
  return section('SERVIDORES PROPIOS',
    h('div', { class: 'dim', text: 'Conecta tus propios servidores: aparecen en MANGA / ANIME / DONGHUA → SERVIDORES. Las credenciales se guardan cifradas con tu cuenta de Windows y no vuelven a mostrarse.' }),
    h('div', { class: 'bar', style: 'margin:0' }, name, type, url),
    h('div', { class: 'bar', style: 'margin:0' }, user, secret, btn('AÑADIR', add, 'primary')),
    hint, list,
    h('div', { class: 'dim', style: 'font-size:11px', text: 'Para que MangaDex, MyAnimeList o tus servidores salgan por el túnel de RED, añade sus dominios en RED → «Sitios por el túnel» (mangadex.org, mangadex.network, myanimelist.net, jikan.moe).' }));
}

/* ── Reglas de detección (AJUSTES) ── */
function rulesSection() {
  const list = h('div', { class: 'chlist' });
  let rules = [];
  const persist = async () => { try { await Z.call('rules.save', { rules }); } catch (e) { toast(e.message, 4500); await load(); } };
  const load = async () => {
    try { rules = await Z.call('rules.list'); } catch (e) { list.textContent = ''; list.append(errorBox(e)); return; }
    paint();
  };
  const paint = () => {
    list.textContent = '';
    if (!rules.length) { list.append(h('div', { class: 'loading', text: 'AÚN NO HAS CREADO REGLAS' })); return; }
    rules.forEach((r, i) => list.append(h('div', { class: 'ch' },
      h('div', { class: 'chl' }, h('div', { class: 'cht', text: `${r.name} · ${r.domain} · ${r.kind.toUpperCase()}` }),
        h('div', { class: 'chs', text: `título: ${r.titleSel}  ·  número: ${r.numberSel || '(de la dirección)'}  ·  ${r.auto ? 'guarda automáticamente' : 'pregunta antes'}` })),
      h('button', { class: 'icon', text: r.enabled ? 'ACTIVA' : 'PAUSADA', onclick: () => { r.enabled = !r.enabled; persist(); paint(); } }),
      h('button', { class: 'icon', text: 'PROBAR', onclick: () => test(r) }),
      h('button', { class: 'icon', text: '✕', onclick: () => { rules.splice(i, 1); persist(); paint(); } }))));
  };

  async function test(r) {
    try {
      const x = await Z.call('rules.test', r);
      alert(`PRUEBA DE LA REGLA «${r.name}»\n\nPágina: ${x.pageTitle}\n\nTÍTULO    ${x.titleFound ? '✓ ' + x.title : '✗ no encontrado'}\n` +
        `NÚMERO    ${x.numberFound ? '✓ ' + x.number : '✗ no encontrado'}\nDIRECCIÓN ✓ ${x.url}\n\n` +
        (x.titleFound && x.numberFound ? 'La regla funciona.' : 'Ajusta los selectores CSS y vuelve a probar.'));
    } catch (e) { alert(e.message); }
  }

  const f = {
    name: h('input', { class: 'inp', placeholder: 'Nombre (p. ej. Mi sitio)', style: 'width:160px' }),
    domain: h('input', { class: 'inp', placeholder: 'dominio.com', style: 'width:170px' }),
    kind: select([['anime', 'ANIME'], ['donghua', 'DONGHUA'], ['manga', 'MANGA / MANHWA']], 'anime'),
    title: h('input', { class: 'inp', placeholder: 'Selector CSS del título, p. ej. .anime__details__title h3', style: 'flex:1;min-width:300px' }),
    number: h('input', { class: 'inp', placeholder: 'Selector CSS del nº de episodio/capítulo (vacío = último número de la dirección)', style: 'flex:1;min-width:300px' }),
    rx: h('input', { class: 'inp', placeholder: 'Expresión del número (opcional)', style: 'width:230px' })
  };
  const auto = h('input', { type: 'checkbox' });
  const add = async () => {
    const r = { id: '', name: f.name.value, domain: f.domain.value, kind: f.kind.value, titleSel: f.title.value, numberSel: f.number.value, numberRegex: f.rx.value, auto: auto.checked, enabled: true };
    try {
      const next = rules.concat([r]);
      await Z.call('rules.save', { rules: next });
      Object.values(f).forEach(i => { if (i.tagName === 'INPUT') i.value = ''; });
      auto.checked = false;
      toast('Regla guardada');
      await load();
    } catch (e) { toast(e.message, 5000); }
  };

  load();
  return section('REGLAS DE DETECCIÓN · TUS SITIOS',
    h('div', { text: 'Para llevar tu progreso cuando ves o lees en otras webs: define con selectores CSS dónde está el título y el número en esa página. Cuando la abras en el navegador, te ofrecerá marcar el episodio o capítulo en tu biblioteca.' }),
    h('div', { class: 'dim', text: 'Solo lee el texto del título y el número de la página que tú tienes abierta (y nunca en ventanas privadas). No descarga, extrae ni reproduce nada de la web.' }),
    h('div', { class: 'bar', style: 'margin:0' }, f.name, f.domain, f.kind),
    h('div', { class: 'bar', style: 'margin:0' }, f.title),
    h('div', { class: 'bar', style: 'margin:0' }, f.number),
    h('div', { class: 'bar', style: 'margin:0' }, f.rx, h('label', { class: 'ck' }, auto, h('span', { text: 'Guardar sin preguntar' })), h('span', { class: 'grow' }), btn('AÑADIR REGLA', add, 'primary')),
    list,
    h('div', { class: 'dim', style: 'font-size:11px', text: 'PROBAR usa una pestaña abierta de ese sitio en la misma ventana del navegador. La portada se toma de MyAnimeList / MangaDex al asociar la serie.' }));
}

/* ═══════════════ Teclado y arranque ═══════════════ */
document.addEventListener('keydown', ev => {
  if (!$('#player').hidden) { playerKey(ev); return; }
  if (!$('#reader').hidden && RD) { readerKey(ev); return; }
  if (!$('#detail').hidden && ev.key === 'Escape') { closeDetail(); ev.preventDefault(); }
});

(async function init() {
  await loadState();
  await pullDetections();
  const back = takeBack();
  if (back) R = back.R;
  render();
  if (back && back.d) reopenDetail(back.d);
  setTimeout(() => checkUpdates(false), 3000);
})();
