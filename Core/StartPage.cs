// Zhaitos Browser - Página de inicio propia (local, sin publicidad ni anuncios de otros navegadores)
using System.Text;
using System.Text.Json;

namespace ZhaidBrowser;

internal sealed record SearchEngineInfo(string Id, string Name, string Url, string Tag);

internal static class StartPage
{
    public const string Host = "zhaid.home";
    public const string Url = "https://zhaid.home/index.html";

    public static string Folder => Path.Combine(Paths.Data, "StartPage");

    /// <summary>Lista cerrada: la página de inicio solo puede elegir uno de estos motores.</summary>
    public static readonly SearchEngineInfo[] Engines =
    {
        new("ddg", "DuckDuckGo", "https://duckduckgo.com/?q=", "D"),
        new("brave", "Brave", "https://search.brave.com/search?q=", "B"),
        new("startpage", "Startpage", "https://www.startpage.com/do/search?q=", "S"),
        new("google", "Google", "https://www.google.com/search?q=", "G"),
        new("bing", "Bing", "https://www.bing.com/search?q=", "Bi"),
        new("wiki", "Wikipedia (es)", "https://es.wikipedia.org/w/index.php?search=", "W"),
        new("perplexity", "Perplexity", "https://www.perplexity.ai/search?q=", "P")
    };

    public static bool IsStartPage(string? url) =>
        !string.IsNullOrEmpty(url) &&
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        u.Scheme == Uri.UriSchemeHttps &&
        string.Equals(u.Host, Host, StringComparison.OrdinalIgnoreCase);

    public static SearchEngineInfo CurrentEngine() =>
        Engines.FirstOrDefault(e => e.Url == Shared.Settings.SearchEngine) ?? Engines[0];

    public static string CurrentEngineId()
    {
        var match = Engines.FirstOrDefault(e => e.Url == Shared.Settings.SearchEngine);
        return match?.Id ?? "ddg";
    }

    public static bool TrySetEngine(string id)
    {
        var engine = Engines.FirstOrDefault(e => e.Id == id);
        if (engine == null) return false;
        Shared.Settings.SearchEngine = engine.Url;
        Store.Save("settings.json", Shared.Settings);
        return true;
    }

    /// <summary>Si el usuario tenía DuckDuckGo como inicio (versiones anteriores), pasa a la página propia.</summary>
    public static void MigrateSettings()
    {
        string home = (Shared.Settings.Home ?? "").Trim().TrimEnd('/');
        if (home.Length == 0 ||
            home.Equals("https://duckduckgo.com", StringComparison.OrdinalIgnoreCase) ||
            home.Equals("https://www.google.com", StringComparison.OrdinalIgnoreCase))
        {
            Shared.Settings.Home = Url;
            Store.Save("settings.json", Shared.Settings);
        }
    }

    public static void EnsureFiles()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, "index.html");
            if (!File.Exists(path) || File.ReadAllText(path) != Html)
                File.WriteAllText(path, Html, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }

    public static string DataScript(bool isPrivate)
    {
        var favorites = Shared.Favorites.Take(12).Select(f => new
        {
            title = string.IsNullOrWhiteSpace(f.Title) ? f.Url : f.Title,
            url = f.Url,
            tag = Initials(f.Url)
        });

        var data = new
        {
            favorites,
            engine = CurrentEngineId(),
            engines = Engines.Select(e => new { id = e.Id, name = e.Name, url = e.Url, tag = e.Tag }),
            blocked = Shared.Blocked,
            profile = AdaptiveEngine.Name(Shared.Engine.Current),
            isPrivate
        };

        return "window.zbLoad && window.zbLoad(" + JsonSerializer.Serialize(data) + ");";
    }

    private static string Initials(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "?";
        string host = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
        string letters = new(host.Where(char.IsLetterOrDigit).Take(2).ToArray());
        return letters.Length == 0 ? "?" : letters.ToUpperInvariant();
    }

    private const string Html = @"<!doctype html>
<html lang=""es"">
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<meta http-equiv=""Content-Security-Policy"" content=""default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:"">
<title>Nueva pestaña</title>
<style>
  :root { --bg:#000; --cell:#141414; --line:#363636; --fg:#ececec; --fg2:#b9b9b9; --dim:#7d7d7d; --accent:#d9c6d3; }
  * { box-sizing:border-box; }
  html,body { margin:0; height:100%; background:var(--bg); color:var(--fg); font-family:Consolas,'Courier New',monospace; }
  body { display:flex; flex-direction:column; align-items:center; overflow-x:hidden; }
  .wrap { width:min(680px,92vw); margin-top:13vh; display:flex; flex-direction:column; align-items:center; }
  .clock { font-family:'Courier New',monospace; font-size:64px; letter-spacing:10px; font-weight:bold; line-height:1; }
  .date { margin-top:10px; font-size:12px; letter-spacing:4px; color:var(--dim); text-transform:uppercase; }
  .private { display:none; margin-top:12px; font-size:11px; letter-spacing:3px; color:var(--accent); border:1px solid #785aa0; padding:4px 10px; }
  .searchwrap { position:relative; width:100%; margin-top:34px; }
  form { width:100%; display:flex; border:1px solid var(--line); background:var(--cell); }
  form:focus-within { border-color:var(--accent); }
  .picker { display:flex; align-items:center; gap:7px; padding:0 10px 0 9px; background:transparent; border:0; border-right:1px solid var(--line); color:var(--fg2); cursor:pointer; font:bold 11px 'Courier New',monospace; letter-spacing:0; }
  .picker:hover, .picker.open { background:#222; color:var(--fg); }
  .mono { min-width:22px; height:22px; padding:0 3px; border:1px solid var(--fg); display:inline-flex; align-items:center; justify-content:center; font:bold 11px 'Courier New',monospace; color:var(--fg); }
  .caret { font-size:9px; color:var(--dim); }
  .start-suggest { display:none; position:absolute; top:calc(100% + 3px); left:0; right:0; z-index:9; background:#0a0a0a; border:1px solid var(--line); box-shadow:0 10px 24px rgba(0,0,0,.72); max-height:286px; overflow:hidden; }
  .start-suggest.show { display:block; }
  .srow { min-height:38px; padding:6px 12px; border-bottom:1px solid #1d1d1d; cursor:pointer; color:var(--fg); font:12px Consolas,monospace; overflow:hidden; white-space:nowrap; text-overflow:ellipsis; }
  .srow:last-child { border-bottom:0; }
  .srow:hover, .srow.sel { background:#242424; }
  .surl { display:block; margin-top:2px; color:var(--dim); font-size:10.5px; overflow:hidden; text-overflow:ellipsis; }
  .menu { display:none; position:absolute; top:calc(100% + 6px); left:0; width:250px; z-index:10; background:#0d0d0d; border:1px solid var(--line); box-shadow:0 10px 30px rgba(0,0,0,.8); padding:6px 0; }
  .menu.show { display:block; }
  .mhead { font-size:10.5px; letter-spacing:2px; color:var(--dim); padding:6px 14px 8px; text-transform:uppercase; }
  .mitem { display:flex; align-items:center; gap:11px; padding:7px 14px; font-size:13px; color:var(--fg2); cursor:pointer; user-select:none; }
  .mitem:hover, .mitem.focus { background:#262626; color:var(--fg); }
  .mitem.on { color:var(--fg); }
  .mitem.on .mono { background:var(--accent); border-color:var(--accent); color:#000; }
  .mitem .key { margin-left:auto; font-size:10.5px; color:var(--dim); }
  .msep { height:1px; background:var(--line); margin:6px 0; }
  input { flex:1; min-width:0; background:transparent; border:0; outline:0; color:var(--fg); font:15px Consolas,monospace; padding:13px 14px; }
  input::placeholder { color:#5c5c5c; }
  button[type=submit] { background:#000; color:var(--fg); border:0; border-left:1px solid var(--line); font:bold 12px 'Courier New',monospace; letter-spacing:2px; padding:0 18px; cursor:pointer; }
  button[type=submit]:hover { background:var(--accent); color:#000; }
  .section { width:100%; margin-top:42px; }
  .head { font-size:10.5px; font-weight:bold; letter-spacing:3px; color:var(--dim); border-bottom:1px solid var(--line); padding-bottom:6px; margin-bottom:14px; }
  .grid { display:grid; grid-template-columns:repeat(auto-fill,minmax(92px,1fr)); gap:10px; }
  .tile { display:flex; flex-direction:column; align-items:center; gap:7px; text-decoration:none; color:var(--fg2); padding:8px 4px; border:1px solid transparent; }
  .tile:hover { border-color:var(--line); color:var(--fg); }
  .tile:hover .box { background:var(--accent); color:#000; border-color:var(--accent); }
  .box { width:46px; height:46px; border:1px solid var(--fg); display:flex; align-items:center; justify-content:center; font:bold 14px 'Courier New',monospace; }
  .name { font-size:10.5px; max-width:88px; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
  .empty { color:var(--dim); font-size:12px; line-height:1.7; }
  .foot { margin-top:auto; padding:22px 0 16px; font-size:10.5px; letter-spacing:2px; color:var(--dim); text-transform:uppercase; }
  .foot b { color:var(--fg2); font-weight:normal; }
</style>
</head>
<body>
  <div class=""wrap"">
    <div class=""clock"" id=""clock"">--:--</div>
    <div class=""date"" id=""date""></div>
    <div class=""private"" id=""private"">VENTANA PRIVADA · NADA SE GUARDA</div>

    <div class=""searchwrap"">
      <form id=""f"" autocomplete=""off"">
        <button type=""button"" class=""picker"" id=""picker"" title=""Elegir buscador"" aria-haspopup=""true"" aria-expanded=""false"">
          <span class=""mono"" id=""pmono"">D</span><span class=""caret"">v</span>
        </button>
        <input id=""q"" placeholder=""Buscar o escribir una dirección..."" autofocus spellcheck=""false"">
        <button type=""submit"">IR</button>
      </form>
      <div class=""menu"" id=""menu"" role=""menu""></div>
      <div class=""start-suggest"" id=""suggest"" role=""listbox""></div>
    </div>

    <div class=""section"">
      <div class=""head"">ACCESO RÁPIDO</div>
      <div class=""grid"" id=""grid""><div class=""empty"">Aún no tienes favoritos.<br>Pulsa FAVORITO o Ctrl+D en cualquier página para añadirla aquí.</div></div>
    </div>
  </div>
  <div class=""foot"" id=""foot"">ESCUDO ACTIVO</div>

<script>
(() => {
  let engines = [{ id:'ddg', name:'DuckDuckGo', url:'https://duckduckgo.com/?q=' }];
  let engine = 'ddg';
  const $ = (id) => document.getElementById(id);
  const days = ['domingo','lunes','martes','miércoles','jueves','viernes','sábado'];
  const months = ['enero','febrero','marzo','abril','mayo','junio','julio','agosto','septiembre','octubre','noviembre','diciembre'];

  const tick = () => {
    const d = new Date();
    $('clock').textContent = String(d.getHours()).padStart(2,'0') + ':' + String(d.getMinutes()).padStart(2,'0');
    $('date').textContent = days[d.getDay()] + ' · ' + d.getDate() + ' de ' + months[d.getMonth()] + ' · ' + d.getFullYear();
  };
  tick();
  setInterval(tick, 10000);

  const isUrl = (s) => /^https?:\/\//i.test(s) || (/^[^\s]+\.[a-z]{2,}(\/.*)?$/i.test(s));

  $('f').addEventListener('submit', (e) => {
    e.preventDefault();
    const s = $('q').value.trim();
    if (!s) return;
    if (isUrl(s)) { location.href = /^https?:\/\//i.test(s) ? s : 'https://' + s; return; }
    const en = engines.find(x => x.id === engine) || engines[0];
    location.href = en.url + encodeURIComponent(s);
  });

  const post = (msg) => { try { window.chrome.webview.postMessage(msg); } catch (x) {} };
  const suggest = $('suggest');
  let suggestions = [];
  let suggestIndex = -1;
  let suggestTimer = 0;
  const hideSuggest = () => { suggest.classList.remove('show'); suggestions = []; suggestIndex = -1; };
  const chooseSuggest = (i) => {
    const x = suggestions[i]; if (!x) return;
    hideSuggest();
    if (x.url) location.href = x.url;
  };
  const paintSuggest = () => {
    suggest.textContent = '';
    suggestions.forEach((x,i) => {
      const r=document.createElement('div'); r.className='srow'+(i===suggestIndex?' sel':'');
      const t=document.createElement('span'); t.textContent=x.title||x.url||''; r.appendChild(t);
      if(x.url){ const u=document.createElement('span'); u.className='surl'; try { const z=new URL(x.url); u.textContent=z.host+(z.pathname==='/'?'':z.pathname); } catch { u.textContent=x.url; } r.appendChild(u); }
      r.addEventListener('mousedown',e=>{e.preventDefault();chooseSuggest(i);}); suggest.appendChild(r);
    });
    suggest.classList.toggle('show', suggestions.length>0);
  };
  $('q').addEventListener('input', () => {
    clearTimeout(suggestTimer); const q=$('q').value.trim(); if(!q){hideSuggest();return;}
    suggestTimer=setTimeout(()=>post({kind:'zb-suggest', query:q}), 70);
  });
  $('q').addEventListener('keydown', e => {
    if(!suggestions.length) return;
    if(e.key==='ArrowDown'){ suggestIndex=Math.min(suggestions.length-1,suggestIndex+1);paintSuggest();e.preventDefault(); }
    else if(e.key==='ArrowUp'){ suggestIndex=Math.max(0,suggestIndex-1);paintSuggest();e.preventDefault(); }
    else if(e.key==='Escape'){ hideSuggest();e.preventDefault(); }
    else if(e.key==='Enter' && suggestIndex>=0){ chooseSuggest(suggestIndex);e.preventDefault();e.stopImmediatePropagation(); }
    else if(e.key==='Tab' && suggestIndex>=0){ $('q').value=suggestions[suggestIndex].url||$('q').value;hideSuggest();e.preventDefault(); }
  });
  document.addEventListener('mousedown',e=>{ if(!e.target.closest('.searchwrap')) hideSuggest(); });
  if(window.chrome && window.chrome.webview) window.chrome.webview.addEventListener('message', e => {
    const m=e.data; if(!m || m.kind!=='zb-suggestions') return;
    suggestions=Array.isArray(m.items)?m.items.slice(0,7):[]; suggestIndex=suggestions.length?0:-1; paintSuggest(); $('q').focus();
  });
  const menu = $('menu');
  const picker = $('picker');
  let items = [];
  let focusIdx = -1;

  const current = () => engines.find(x => x.id === engine) || engines[0];

  const updatePicker = () => {
    const en = current();
    $('pmono').textContent = en.tag || en.name[0];
    $('q').placeholder = 'Buscar con ' + en.name + ' o escribir una dirección...';
  };

  const closeMenu = () => {
    menu.classList.remove('show');
    picker.classList.remove('open');
    picker.setAttribute('aria-expanded', 'false');
    focusIdx = -1;
  };

  const addItem = (tag, text, key, on, action) => {
    const it = document.createElement('div');
    it.className = 'mitem' + (on ? ' on' : '');
    it.setAttribute('role', 'menuitem');
    const m = document.createElement('span');
    m.className = 'mono';
    m.textContent = tag;
    const t = document.createElement('span');
    t.textContent = text;
    it.appendChild(m);
    it.appendChild(t);
    if (key) { const k = document.createElement('span'); k.className = 'key'; k.textContent = key; it.appendChild(k); }
    it.addEventListener('click', () => { closeMenu(); action(); });
    menu.appendChild(it);
    items.push(it);
  };

  const buildMenu = () => {
    menu.textContent = '';
    items = [];
    const h = document.createElement('div');
    h.className = 'mhead';
    h.textContent = 'Buscar con:';
    menu.appendChild(h);
    engines.forEach(en => addItem(en.tag || en.name[0], en.name, '', en.id === engine, () => {
      engine = en.id;
      updatePicker();
      post({ kind: 'zb-engine', engine: en.id });
      const s = $('q').value.trim();
      if (s && !isUrl(s)) location.href = en.url + encodeURIComponent(s);
      else $('q').focus();
    }));
    const sep = document.createElement('div');
    sep.className = 'msep';
    menu.appendChild(sep);
    addItem('*', 'Favoritos', '', false, () => post({ kind: 'zb-action', engine: 'favorites' }));
    addItem('H', 'Historial', 'Ctrl+H', false, () => post({ kind: 'zb-action', engine: 'history' }));
    addItem('K', 'Llaves', '', false, () => post({ kind: 'zb-action', engine: 'vault' }));
    addItem('B', 'Biblioteca', 'Ctrl+Mayús+B', false, () => post({ kind: 'zb-action', engine: 'library' }));
  };

  const openMenu = () => {
    buildMenu();
    menu.classList.add('show');
    picker.classList.add('open');
    picker.setAttribute('aria-expanded', 'true');
  };

  const setFocus = (i) => {
    items.forEach(x => x.classList.remove('focus'));
    focusIdx = (i + items.length) % items.length;
    items[focusIdx].classList.add('focus');
  };

  picker.addEventListener('click', (e) => {
    e.stopPropagation();
    menu.classList.contains('show') ? closeMenu() : openMenu();
  });
  document.addEventListener('click', (e) => { if (!menu.contains(e.target)) closeMenu(); });
  document.addEventListener('keydown', (e) => {
    if (!menu.classList.contains('show')) return;
    if (e.key === 'Escape') { closeMenu(); $('q').focus(); e.preventDefault(); }
    else if (e.key === 'ArrowDown') { setFocus(focusIdx + 1); e.preventDefault(); }
    else if (e.key === 'ArrowUp') { setFocus(focusIdx - 1); e.preventDefault(); }
    else if (e.key === 'Enter' && focusIdx >= 0) { items[focusIdx].click(); e.preventDefault(); }
  });
  updatePicker();

  window.zbLoad = (data) => {
    if (!data) return;
    engines = data.engines || engines;
    engine = data.engine || engine;
    updatePicker();
    $('private').style.display = data.isPrivate ? 'inline-block' : 'none';

    const grid = $('grid');
    if (data.favorites && data.favorites.length) {
      grid.textContent = '';
      data.favorites.forEach(f => {
        if (!/^https?:\/\//i.test(f.url)) return;
        const a = document.createElement('a');
        a.className = 'tile';
        a.href = f.url;
        a.title = f.title;
        const box = document.createElement('div');
        box.className = 'box';
        box.textContent = f.tag;
        const name = document.createElement('div');
        name.className = 'name';
        name.textContent = f.title;
        a.appendChild(box);
        a.appendChild(name);
        grid.appendChild(a);
      });
    }

    const foot = $('foot');
    foot.textContent = '';
    const parts = [['ESCUDO', data.blocked + ' bloqueados'], ['PERFIL', data.profile], ['BUSCADOR', current().name]];
    parts.forEach((p, i) => {
      if (i) foot.appendChild(document.createTextNode('   ·   '));
      foot.appendChild(document.createTextNode(p[0] + ' '));
      const b = document.createElement('b');
      b.textContent = p[1];
      foot.appendChild(b);
    });
  };
})();
</script>
</body>
</html>";
}

internal sealed class EngineMsg
{
    public string kind { get; set; } = "";
    public string engine { get; set; } = "";
    public string query { get; set; } = "";
}
