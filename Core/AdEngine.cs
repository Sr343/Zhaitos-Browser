// Zhaid Browser - Motor de bloqueo de anuncios y rastreadores.
// Lee las mismas listas que usa Brave (EasyList, EasyPrivacy, uBlock Origin y las propias de Brave) y las aplica con la
// misma idea que el motor de Brave: reglas de red indexadas por "token" + filtros cosméticos + scriptlets.
// Solo trabaja en memoria y es de solo lectura una vez construido, así que se puede consultar desde cualquier hilo.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZhaidBrowser;

[Flags]
internal enum ReqType : ushort
{
    None = 0, Document = 1, Subdocument = 2, Script = 4, Stylesheet = 8, Image = 16, Media = 32, Font = 64,
    Xhr = 128, Ping = 256, WebSocket = 512, Object = 1024, Other = 2048,
    /// <summary>V88 · Ventana o pestaña emergente (opción $popup de uBlock Origin).</summary>
    Popup = 4096,
    AllDefault = Subdocument | Script | Stylesheet | Image | Media | Font | Xhr | Ping | WebSocket | Object | Other
}

[Flags]
internal enum PageFlags : byte { None = 0, AllowAll = 1, NoGeneric = 2, NoCosmetic = 4 }

/// <summary>Datos de una petición, calculados una sola vez.</summary>
internal sealed class Ctx
{
    public readonly string Url, UrlLower, Host, PageHost;
    public readonly int HostStart, HostEnd;
    public readonly bool Third;
    public readonly ReqType Type;

    public Ctx(string url, string pageHost, ReqType type)
    {
        Url = url;
        UrlLower = url.ToLowerInvariant();
        int s = url.IndexOf("://", StringComparison.Ordinal);
        s = s < 0 ? 0 : s + 3;
        int e = s;
        while (e < url.Length && url[e] != '/' && url[e] != '?' && url[e] != '#' && url[e] != ':') e++;
        HostStart = s;
        HostEnd = e;
        Host = UrlLower.Substring(s, e - s);
        PageHost = pageHost;
        Type = type;
        Third = pageHost.Length > 0 && AdEngine.RegDomain(Host) != AdEngine.RegDomain(pageHost);
    }
}

internal sealed class NetRule
{
    public string Pattern = "*";
    public bool HostAnchor, StartAnchor, EndAnchor, MatchCase, Important;
    public ReqType Types = ReqType.AllDefault;
    public sbyte Party;
    public string[]? DomInc, DomExc;
    /// <summary>V88 · $denyallow: la regla no se aplica a estos dominios de destino.</summary>
    public string[]? DenyAllow;
    public string? Redirect;
    public Regex? Rx;
    public string? RxLiteral;
    public PageFlags PageFlag;

    public bool OptionsMatch(Ctx c)
    {
        if ((Types & c.Type) == ReqType.None) return false;
        if (DenyAllow != null)
            foreach (string d in DenyAllow)
                if (DomainMatch(c.Host, d)) return false;
        if (Party > 0 && !c.Third) return false;
        if (Party < 0 && c.Third) return false;
        if (DomInc != null || DomExc != null)
        {
            string ph = c.PageHost;
            if (DomExc != null)
                foreach (string d in DomExc)
                    if (DomainMatch(ph, d)) return false;
            if (DomInc != null)
            {
                bool ok = false;
                foreach (string d in DomInc)
                    if (DomainMatch(ph, d)) { ok = true; break; }
                if (!ok) return false;
            }
        }
        return true;
    }

    public bool Matches(Ctx c) => OptionsMatch(c) && PatternMatch(c);

    public bool PatternMatch(Ctx c)
    {
        if (Rx != null)
        {
            if (RxLiteral != null && c.UrlLower.IndexOf(RxLiteral, StringComparison.Ordinal) < 0) return false;
            try { return Rx.IsMatch(c.Url); }
            catch (RegexMatchTimeoutException) { return false; }
        }

        string url = MatchCase ? c.Url : c.UrlLower;
        if (HostAnchor)
        {
            for (int i = c.HostStart; i < c.HostEnd; i++)
                if ((i == c.HostStart || url[i - 1] == '.') && Glob(Pattern, 0, url, i, EndAnchor)) return true;
            return false;
        }
        if (StartAnchor) return Glob(Pattern, 0, url, 0, EndAnchor);
        for (int i = 0; i <= url.Length; i++)
            if (Glob(Pattern, 0, url, i, EndAnchor)) return true;
        return false;
    }

    /// <summary>Coincidencia con comodines: '*' cualquier texto, '^' separador (o fin de la dirección).</summary>
    private static bool Glob(string p, int pi, string u, int ui, bool end)
    {
        while (true)
        {
            if (pi >= p.Length) return !end || ui == u.Length;
            char c = p[pi];
            if (c == '*')
            {
                while (pi < p.Length && p[pi] == '*') pi++;
                if (pi >= p.Length) return true;
                for (int k = ui; k <= u.Length; k++)
                    if (Glob(p, pi, u, k, end)) return true;
                return false;
            }
            if (c == '^')
            {
                if (ui >= u.Length) { pi++; continue; }
                if (!IsSep(u[ui])) return false;
                pi++;
                ui++;
                continue;
            }
            if (ui >= u.Length || u[ui] != c) return false;
            pi++;
            ui++;
        }
    }

    private static bool IsSep(char ch) =>
        !((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') ||
          ch == '_' || ch == '-' || ch == '.' || ch == '%');

    public static bool DomainMatch(string host, string d)
    {
        if (host.Length == 0) return false;
        if (d.EndsWith(".*", StringComparison.Ordinal))
        {
            string b = d.Substring(0, d.Length - 2);
            return host.StartsWith(b + ".", StringComparison.Ordinal) || host.Contains("." + b + ".");
        }
        return host == d || host.EndsWith("." + d, StringComparison.Ordinal);
    }
}

/// <summary>Conjunto de reglas con índices: por dominio (||dominio^), por token y listas sin token.</summary>
internal sealed class RuleSet
{
    private readonly Dictionary<string, List<NetRule>> _hosts = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, List<NetRule>> _tokens = new();
    private readonly List<NetRule> _loose = new();
    private readonly List<NetRule> _regexes = new();
    public int Count { get; private set; }

    public void Add(NetRule r)
    {
        Count++;
        if (r.Rx != null) { _regexes.Add(r); return; }

        if (HostKey(r, out string key))
        {
            if (!_hosts.TryGetValue(key, out var hl)) _hosts[key] = hl = new List<NetRule>(1);
            hl.Add(r);
            return;
        }

        string? tok = PickToken(r);
        if (tok == null) { _loose.Add(r); return; }
        uint h = Hash(tok);
        if (!_tokens.TryGetValue(h, out var tl)) _tokens[h] = tl = new List<NetRule>(1);
        tl.Add(r);
    }

    public NetRule? Find(Ctx c)
    {
        if (_hosts.Count > 0)
        {
            string h = c.Host;
            int i = 0;
            while (true)
            {
                string key = i == 0 ? h : h.Substring(i);
                if (_hosts.TryGetValue(key, out var hl))
                    foreach (var r in hl)
                        if (r.OptionsMatch(c)) return r;
                int dot = h.IndexOf('.', i);
                if (dot < 0) break;
                i = dot + 1;
            }
        }

        string u = c.UrlLower;
        int n = u.Length, p = 0, runs = 0;
        while (p < n && runs < 160)
        {
            while (p < n && !AdEngine.IsAlnum(u[p])) p++;
            int s = p;
            uint hash = 2166136261;
            while (p < n && AdEngine.IsAlnum(u[p])) { hash = unchecked((hash ^ u[p]) * 16777619); p++; }
            if (p == s) continue;
            runs++;
            if (_tokens.TryGetValue(hash, out var tl))
                foreach (var r in tl)
                    if (r.Matches(c)) return r;
        }

        foreach (var r in _loose)
            if (r.Matches(c)) return r;
        foreach (var r in _regexes)
            if (r.Matches(c)) return r;
        return null;
    }

    private static uint Hash(string s)
    {
        uint h = 2166136261;
        foreach (char ch in s) h = unchecked((h ^ ch) * 16777619);
        return h;
    }

    private static bool HostKey(NetRule r, out string key)
    {
        key = "";
        if (!r.HostAnchor || r.EndAnchor || r.MatchCase) return false;
        string p = r.Pattern;
        if (p.Length < 4 || p[p.Length - 1] != '^') return false;
        string h = p.Substring(0, p.Length - 1);
        if (h.IndexOf('.') < 0 || h[0] == '.' || h[h.Length - 1] == '.') return false;
        foreach (char ch in h)
            if (!((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '.' || ch == '-')) return false;
        key = h;
        return true;
    }

    /// <summary>Trozo alfanumérico más largo del patrón que seguro coincide con un token completo de la dirección.</summary>
    private static string? PickToken(NetRule r)
    {
        string p = r.Pattern;
        string? best = null;
        int i = 0;
        while (i < p.Length)
        {
            if (!AdEngine.IsAlnum(p[i])) { i++; continue; }
            int s = i;
            while (i < p.Length && AdEngine.IsAlnum(p[i])) i++;
            int e = i;
            bool leftOk = s == 0 ? (r.HostAnchor || r.StartAnchor) : p[s - 1] != '*';
            bool rightOk = e == p.Length ? r.EndAnchor : p[e] != '*';
            if (!leftOk || !rightOk) continue;
            if (best == null || e - s > best.Length) best = p.Substring(s, e - s);
        }
        return best?.ToLowerInvariant();
    }
}

internal sealed class ScriptletCall
{
    public string Name = "";
    public string[] Args = Array.Empty<string>();
    public string Key => Name + "|" + string.Join("|", Args);
}

internal sealed class AdEngine
{
    private RuleSet _important = new(), _block = new(), _allow = new();
    /// <summary>Fase 4 · Motor de red en Rust (null si zhaitos_core no esta o ZHAID_RUST_CORE=off).</summary>
    private RustNetFilter? _rust;
    private StringBuilder? _rustLines;
    /// <summary>Fase 7 · Filtros cosmeticos y scriptlets en Rust.</summary>
    private RustCosFilter? _rustCos;
    private StringBuilder? _rustCosLines;
    private readonly List<NetRule> _pageRules = new();

    private readonly Dictionary<string, List<string>> _hide = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _cosExc = new(StringComparer.Ordinal);
    private readonly HashSet<string> _globalExc = new(StringComparer.Ordinal);
    private readonly HashSet<string> _genClass = new(StringComparer.Ordinal);
    private readonly HashSet<string> _genId = new(StringComparer.Ordinal);
    private readonly List<string> _genOther = new();
    private readonly Dictionary<string, List<ScriptletCall>> _scr = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _scrExc = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _proc = new(StringComparer.Ordinal);

    private int _managedNetCount = -1;
    public int NetCount => _managedNetCount >= 0 ? _managedNetCount : _important.Count + _block.Count + _allow.Count;
    /// <summary>Motor de red que se esta usando (para el diagnostico del Escudo).</summary>
    public string NetBackend => _rust == null ? "C#" : RustCore.Active ? "Rust" : "C# (Rust en sombra)";
    public int CosmeticCount { get; private set; }
    public int ScriptletCount { get; private set; }
    /// <summary>V88 · Filtros procedurales (:has-text, :matches-css, :upward...) que se ejecutan con un script.</summary>
    public int ProceduralCount { get; private set; }

    /// <summary>V88 · Reglas que el motor no entiende, agrupadas por motivo (para el diagnóstico del Escudo).</summary>
    public readonly Dictionary<string, int> Skipped = new(StringComparer.Ordinal);
    public int SkippedCount => Skipped.Values.Sum();

    private void Skip(string why) => Skipped[why] = Skipped.TryGetValue(why, out int n) ? n + 1 : 1;

    public string SkippedSummary(int max = 6)
    {
        if (Skipped.Count == 0) return "ninguna";
        var top = Skipped.OrderByDescending(k => k.Value).Take(max).Select(k => $"{k.Key} x{k.Value:N0}");
        return $"{SkippedCount:N0} ({string.Join(", ", top)})";
    }

    // ═════════════ Construcción ═════════════

    public static AdEngine Build(IEnumerable<string> texts)
    {
        var e = new AdEngine();
        var all = texts.ToList();
        var bad = new HashSet<string>(StringComparer.Ordinal);

        foreach (string t in all)
            foreach (string line in Lines(t))
                if (line.IndexOf("badfilter", StringComparison.Ordinal) >= 0 && BadKey(line) is string k) bad.Add(k);

        if (RustCore.Available) { e._rustLines = new StringBuilder(1 << 20); e._rustCosLines = new StringBuilder(1 << 20); }
        foreach (string t in all) e.Ingest(t, bad);
        e.Finish();
        e.AttachRust(bad);
        return e;
    }

    private static IEnumerable<string> Lines(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            int j = text.IndexOf('\n', i);
            if (j < 0) j = text.Length;
            string line = text.Substring(i, j - i).Trim();
            i = j + 1;
            if (line.Length > 0) yield return line;
        }
    }

    private static string? BadKey(string line)
    {
        int d = line.LastIndexOf('$');
        if (d < 0) return null;
        string[] parts = line.Substring(d + 1).Split(',');
        var keep = parts.Where(p => !string.Equals(p.Trim(), "badfilter", StringComparison.OrdinalIgnoreCase)).ToList();
        if (keep.Count == parts.Length) return null;
        return keep.Count == 0 ? line.Substring(0, d) : line.Substring(0, d + 1) + string.Join(",", keep);
    }

    private void Ingest(string text, HashSet<string> bad)
    {
        var stack = new List<bool>();
        foreach (string line in Lines(text))
        {
            char c0 = line[0];
            if (c0 == '!')
            {
                if (line.StartsWith("!#if ", StringComparison.Ordinal)) stack.Add(EvalCond(line.Substring(5).Trim()));
                else if (line.StartsWith("!#else", StringComparison.Ordinal) && stack.Count > 0) stack[stack.Count - 1] = !stack[stack.Count - 1];
                else if (line.StartsWith("!#endif", StringComparison.Ordinal) && stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                continue;
            }
            if (c0 == '[') continue;
            if (stack.Count > 0 && stack.Contains(false)) continue;
            if (TryCosmetic(line)) { _rustCosLines?.Append(line).Append('\n'); continue; }
            _rustLines?.Append(line).Append('\n');
            ParseNetwork(line, bad);
        }
    }

    private static bool EvalCond(string cond)
    {
        foreach (string orPart in cond.Split(new[] { "||" }, StringSplitOptions.None))
        {
            bool all = true;
            foreach (string andPart in orPart.Split(new[] { "&&" }, StringSplitOptions.None))
            {
                string t = andPart.Trim();
                bool neg = t.StartsWith("!", StringComparison.Ordinal);
                if (neg) t = t.Substring(1).Trim();
                bool v = t == "env_chromium" || t == "ext_ublock" || t == "env_windows";
                if (v == neg) { all = false; break; }
            }
            if (all) return true;
        }
        return false;
    }

    private void Finish()
    {
        foreach (string g in _globalExc)
        {
            if (g.Length > 1 && g[0] == '.') _genClass.Remove(g.Substring(1));
            else if (g.Length > 1 && g[0] == '#') _genId.Remove(g.Substring(1));
        }
        _genOther.RemoveAll(s => _globalExc.Contains(s));
    }

    // ───────────── Filtros cosméticos y scriptlets ─────────────

    private static readonly string[] UnsupportedSel =
    {
        ":has-text(", ":-abp-", ":xpath(", ":matches-", ":min-text-length(", ":upward(", ":nth-ancestor(", ":others(",
        ":remove(", ":style(", ":watch-attr(", ":contains(", "::", "{", "}", ":-js(", ":shadow(", "^responseheader(", "<"
    };

    private static readonly string[] ProcOps =
    {
        ":has-text(", ":-abp-contains(", ":contains(", ":matches-css(", ":upward(", ":nth-ancestor(", ":remove(", ":style(", ":xpath("
    };

    private static readonly string[] ProcBad =
    {
        ":min-text-length(", ":others(", ":watch-attr(", ":matches-css-before(", ":matches-css-after(", ":matches-attr(",
        ":matches-path(", ":matches-media(", ":matches-property(", ":shadow(", ":-js(", "^responseheader(", "::", "{", "}", "<",
        ":-abp-has(", ":-abp-properties("
    };

    /// <summary>V88 · Selector con operadores procedurales que se resuelven con JavaScript en la página.</summary>
    private static bool IsProcedural(string sel)
    {
        if (sel.Length == 0 || sel.Length > 500) return false;
        bool any = false;
        foreach (string op in ProcOps)
            if (sel.IndexOf(op, StringComparison.Ordinal) >= 0) { any = true; break; }
        if (!any) return false;
        foreach (string bad in ProcBad)
            if (sel.IndexOf(bad, StringComparison.Ordinal) >= 0) return false;
        return Balanced(sel);
    }

    private static bool SelectorOk(string sel)
    {
        if (sel.Length == 0 || sel.Length > 500) return false;
        foreach (string bad in UnsupportedSel)
            if (sel.IndexOf(bad, StringComparison.Ordinal) >= 0) return false;
        return Balanced(sel);
    }

    /// <summary>Un paréntesis, corchete o comilla sin cerrar puede invalidar todo el CSS que lo rodea.</summary>
    private static bool Balanced(string sel)
    {
        var stack = new Stack<char>();
        char quote = '\0';
        for (int i = 0; i < sel.Length; i++)
        {
            char ch = sel[i];
            if (ch == '\\') { i++; continue; }
            if (quote != '\0') { if (ch == quote) quote = '\0'; continue; }
            if (ch == '"' || ch == '\'') { quote = ch; continue; }
            if (ch == '(' || ch == '[') stack.Push(ch);
            else if (ch == ')') { if (stack.Count == 0 || stack.Pop() != '(') return false; }
            else if (ch == ']') { if (stack.Count == 0 || stack.Pop() != '[') return false; }
        }
        return stack.Count == 0 && quote == '\0';
    }

    private static bool SimpleName(string s, int start)
    {
        if (s.Length <= start) return false;
        for (int i = start; i < s.Length; i++)
        {
            char ch = s[i];
            if (!(AdEngine.IsAlnum(ch) || ch == '_' || ch == '-')) return false;
        }
        return true;
    }

    private static List<string> GetList(Dictionary<string, List<string>> d, string k)
    {
        if (!d.TryGetValue(k, out var l)) d[k] = l = new List<string>();
        return l;
    }

    private static HashSet<string> GetSet(Dictionary<string, HashSet<string>> d, string k)
    {
        if (!d.TryGetValue(k, out var s)) d[k] = s = new HashSet<string>(StringComparer.Ordinal);
        return s;
    }

    private bool TryCosmetic(string line)
    {
        int idx = -1, len = 0;
        char kind = '#';
        for (int i = 0; i < line.Length - 1; i++)
        {
            if (line[i] != '#') continue;
            char n1 = line[i + 1];
            if (n1 == '#') { idx = i; len = 2; kind = '#'; break; }
            if (i + 2 < line.Length && line[i + 2] == '#' && (n1 == '@' || n1 == '?' || n1 == '$' || n1 == '%'))
            {
                idx = i; len = 3; kind = n1 == '@' ? '@' : 'x'; break;
            }
            if (i + 3 < line.Length && n1 == '@' && line[i + 3] == '#' &&
                (line[i + 2] == '?' || line[i + 2] == '$' || line[i + 2] == '%'))
            {
                idx = i; len = 4; kind = 'x'; break;
            }
        }
        if (idx < 0) return false;

        string doms = line.Substring(0, idx);
        foreach (char ch in doms)
            if (!(IsAlnum(ch) || ch == '.' || ch == ',' || ch == '~' || ch == '*' || ch == '-' || ch == '_')) return false;
        if (kind == 'x') return true;

        string sel = line.Substring(idx + len).Trim();
        if (sel.Length == 0) return true;

        var hosts = new List<string>();
        var negs = new List<string>();
        if (doms.Length > 0)
        {
            foreach (string raw in doms.Split(','))
            {
                string d = raw.Trim().ToLowerInvariant();
                if (d.Length == 0) continue;
                if (d.IndexOf('*') >= 0) return true;
                if (d[0] == '~') negs.Add(d.Substring(1)); else hosts.Add(d);
            }
        }

        if (sel.StartsWith("+js(", StringComparison.Ordinal) && sel.EndsWith(")", StringComparison.Ordinal))
        {
            string inner = sel.Substring(4, sel.Length - 5);
            var call = ParseScriptlet(inner);
            if (call == null)
            {
                int comma = inner.IndexOf(',');
                Skip("+js " + (comma < 0 ? inner : inner.Substring(0, comma)).Trim());
                return true;
            }
            var targets = hosts.Count == 0 ? new List<string> { "" } : hosts;
            foreach (string h in targets)
            {
                if (kind == '@') GetSet(_scrExc, h).Add(call.Key);
                else
                {
                    if (!_scr.TryGetValue(h, out var l)) _scr[h] = l = new List<ScriptletCall>();
                    l.Add(call);
                    ScriptletCount++;
                }
            }
            return true;
        }

        if (IsProcedural(sel))
        {
            if (hosts.Count == 0) { Skip("filtro procedural generico"); return true; }
            if (kind == '@')
            {
                foreach (string h in hosts) GetSet(_cosExc, h).Add(sel);
                return true;
            }
            foreach (string h in hosts) GetList(_proc, h).Add(sel);
            ProceduralCount++;
            return true;
        }

        if (!SelectorOk(sel)) { Skip("selector no soportado"); return true; }

        if (kind == '@')
        {
            if (hosts.Count == 0) _globalExc.Add(sel);
            else foreach (string h in hosts) GetSet(_cosExc, h).Add(sel);
            return true;
        }

        CosmeticCount++;
        if (hosts.Count > 0)
        {
            foreach (string h in hosts) GetList(_hide, h).Add(sel);
            return true;
        }

        foreach (string n in negs) GetSet(_cosExc, n).Add(sel);
        if (sel[0] == '.' && SimpleName(sel, 1)) _genClass.Add(sel.Substring(1));
        else if (sel[0] == '#' && SimpleName(sel, 1)) _genId.Add(sel.Substring(1));
        else if (_genOther.Count < 4000) _genOther.Add(sel);
        return true;
    }

    private static readonly Dictionary<string, string> ScriptletNames = new(StringComparer.Ordinal)
    {
        ["set-constant"] = "set-constant", ["set"] = "set-constant",
        ["abort-on-property-read"] = "abort-on-property-read", ["aopr"] = "abort-on-property-read",
        ["abort-on-property-write"] = "abort-on-property-write", ["aopw"] = "abort-on-property-write",
        ["json-prune"] = "json-prune",
        // V88 · compatibilidad con más scriptlets de uBlock Origin (nombres en minúsculas).
        ["no-window-open-if"] = "no-window-open-if", ["nowoif"] = "no-window-open-if", ["window.open-defuser"] = "no-window-open-if",
        ["abort-current-script"] = "abort-current-script", ["acs"] = "abort-current-script",
        ["abort-current-inline-script"] = "abort-current-script", ["acis"] = "abort-current-script",
        ["abort-on-stack-trace"] = "abort-on-stack-trace", ["aost"] = "abort-on-stack-trace",
        ["remove-attr"] = "remove-attr", ["ra"] = "remove-attr",
        ["remove-class"] = "remove-class", ["rc"] = "remove-class",
        ["prevent-addeventlistener"] = "prevent-addEventListener", ["addeventlistener-defuser"] = "prevent-addEventListener",
        ["aeld"] = "prevent-addEventListener",
        ["prevent-settimeout"] = "prevent-setTimeout", ["no-settimeout-if"] = "prevent-setTimeout",
        ["settimeout-defuser"] = "prevent-setTimeout", ["nostif"] = "prevent-setTimeout",
        ["prevent-setinterval"] = "prevent-setInterval", ["no-setinterval-if"] = "prevent-setInterval",
        ["setinterval-defuser"] = "prevent-setInterval", ["nosiif"] = "prevent-setInterval",
        ["disable-newtab-links"] = "disable-newtab-links"
    };

    /// <summary>Scriptlets que solo funcionan si traen un primer argumento.</summary>
    private static readonly HashSet<string> NeedsFirstArg = new(StringComparer.Ordinal)
    {
        "set-constant", "abort-on-property-read", "abort-on-property-write", "json-prune",
        "abort-current-script", "abort-on-stack-trace", "remove-attr", "remove-class"
    };

    private static ScriptletCall? ParseScriptlet(string inner)
    {
        var args = new List<string>();
        var sb = new StringBuilder();
        for (int i = 0; i < inner.Length; i++)
        {
            char ch = inner[i];
            if (ch == '\\' && i + 1 < inner.Length && inner[i + 1] == ',') { sb.Append(','); i++; }
            else if (ch == ',') { args.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(ch);
        }
        args.Add(sb.ToString().Trim());

        string name = args[0].ToLowerInvariant();
        if (name.EndsWith(".js", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 3);
        if (!ScriptletNames.TryGetValue(name, out string? canonical)) return null;
        args.RemoveAt(0);
        if (args.Count > 6) return null;
        if (NeedsFirstArg.Contains(canonical) && (args.Count == 0 || args[0].Length == 0)) return null;
        if (args.Count == 1 && args[0].Length == 0) args.Clear();
        return new ScriptletCall { Name = canonical, Args = args.ToArray() };
    }

    // ───────────── Reglas de red ─────────────

    private static int OptionDollar(string body)
    {
        int d = body.LastIndexOf('$');
        if (d < 0 || d == body.Length - 1) return -1;
        for (int i = d + 1; i < body.Length; i++)
        {
            char ch = body[i];
            bool ok = IsAlnum(ch) || ch == '_' || ch == '-' || ch == '=' || ch == '~' || ch == '|' || ch == ',' ||
                      ch == '.' || ch == '*' || ch == ':' || ch == ' ' || ch == '+';
            if (!ok) return -1;
        }
        return d;
    }

    private void ParseNetwork(string line, HashSet<string> bad)
    {
        if (bad.Contains(line)) return;

        bool exc = false;
        string body = line;
        if (body.StartsWith("@@", StringComparison.Ordinal)) { exc = true; body = body.Substring(2); }

        string pat = body, opts = "";
        int d = OptionDollar(body);
        if (d >= 0) { pat = body.Substring(0, d); opts = body.Substring(d + 1); }

        var r = new NetRule();
        ReqType inc = ReqType.None, ex = ReqType.None;
        PageFlags pf = PageFlags.None;
        bool docOpt = false;

        if (opts.Length > 0)
        {
            foreach (string raw in opts.Split(','))
            {
                string o = raw.Trim();
                if (o.Length == 0) continue;
                bool neg = o[0] == '~';
                if (neg) o = o.Substring(1);
                string val = "";
                int eq = o.IndexOf('=');
                if (eq >= 0) { val = o.Substring(eq + 1); o = o.Substring(0, eq); }
                o = o.ToLowerInvariant();

                ReqType t;
                switch (o)
                {
                    case "third-party": case "3p": r.Party = (sbyte)(neg ? -1 : 1); continue;
                    case "first-party": case "1p": r.Party = (sbyte)(neg ? 1 : -1); continue;
                    case "important": r.Important = true; continue;
                    case "match-case": r.MatchCase = true; continue;
                    case "badfilter": return;
                    case "domain": if (!ParseDomains(val, r)) return; continue;
                    case "redirect": r.Redirect = val.Length > 0 ? val : null; continue;
                    case "generichide": case "ghide": pf |= PageFlags.NoGeneric; continue;
                    case "elemhide": case "ehide": pf |= PageFlags.NoCosmetic; continue;
                    case "document": case "doc": if (!neg) docOpt = true; continue;
                    case "all": inc |= ReqType.AllDefault | ReqType.Document | ReqType.Popup; continue;
                    case "popup": case "popunder": t = ReqType.Popup; break;
                    case "from": if (!ParseDomains(val, r)) return; continue;
                    case "strict3p": r.Party = (sbyte)(neg ? -1 : 1); continue;
                    case "strict1p": r.Party = (sbyte)(neg ? 1 : -1); continue;
                    case "empty": case "mp4": continue;
                    case "denyallow":
                    {
                        var deny = ParseDenyAllow(val);
                        if (deny == null) { Skip("$denyallow"); return; }
                        r.DenyAllow = deny;
                        continue;
                    }
                    case "script": t = ReqType.Script; break;
                    case "image": t = ReqType.Image; break;
                    case "stylesheet": case "css": t = ReqType.Stylesheet; break;
                    case "xmlhttprequest": case "xhr": t = ReqType.Xhr; break;
                    case "subdocument": case "frame": t = ReqType.Subdocument; break;
                    case "media": t = ReqType.Media; break;
                    case "font": t = ReqType.Font; break;
                    case "object": case "object-subrequest": t = ReqType.Object; break;
                    case "ping": t = ReqType.Ping; break;
                    case "websocket": t = ReqType.WebSocket; break;
                    case "other": t = ReqType.Other; break;
                    default: Skip("$" + o); return; // opción no soportada: la regla completa se omite (más seguro que aplicarla mal)
                }
                if (neg) ex |= t; else inc |= t;
            }
        }

        if (docOpt && !exc) inc |= ReqType.Document;
        r.Types = (inc != ReqType.None ? inc : ReqType.AllDefault) & ~ex;
        if (r.Types == ReqType.None && !(exc && (pf != PageFlags.None || docOpt))) return;

        if (!ParsePattern(pat, r)) return;

        if (exc && (pf != PageFlags.None || docOpt))
        {
            r.PageFlag = pf | (docOpt ? PageFlags.AllowAll : PageFlags.None);
            r.Types = ReqType.Document;
            _pageRules.Add(r);
            return;
        }
        if (pf != PageFlags.None) return;

        // Un patrón vacío sin ninguna restricción bloquearía todo: se descarta.
        if (!exc && r.Pattern == "*" && r.Rx == null && r.Party == 0 && r.DomInc == null && r.Types == ReqType.AllDefault) return;

        if (exc) _allow.Add(r);
        else if (r.Important) _important.Add(r);
        else _block.Add(r);
    }

    private static string[]? ParseDenyAllow(string val)
    {
        var list = new List<string>();
        foreach (string raw in val.Split('|'))
        {
            string d = raw.Trim().ToLowerInvariant();
            if (d.Length == 0) continue;
            if (d[0] == '~' || d[0] == '/' || d.IndexOf('*') >= 0) return null;
            list.Add(d);
        }
        return list.Count > 0 ? list.ToArray() : null;
    }

    private static bool ParseDomains(string val, NetRule r)
    {
        var inc = new List<string>();
        var exc = new List<string>();
        foreach (string raw in val.Split('|'))
        {
            string d = raw.Trim().ToLowerInvariant();
            if (d.Length == 0) continue;
            bool neg = d[0] == '~';
            if (neg) d = d.Substring(1);
            if (d.Length == 0 || d[0] == '/') return false;
            int star = d.IndexOf('*');
            if (star >= 0 && !(star == d.Length - 1 && d.EndsWith(".*", StringComparison.Ordinal))) return false;
            if (neg) exc.Add(d); else inc.Add(d);
        }
        if (inc.Count > 0) r.DomInc = inc.ToArray();
        if (exc.Count > 0) r.DomExc = exc.ToArray();
        return inc.Count + exc.Count > 0;
    }

    private static bool ParsePattern(string pat, NetRule r)
    {
        if (pat.Length >= 3 && pat[0] == '/' && pat[pat.Length - 1] == '/')
        {
            string inner = pat.Substring(1, pat.Length - 2);
            string? lit = RegexLiteral(inner);
            if (lit == null) return false;
            try
            {
                r.Rx = new Regex(inner, RegexOptions.CultureInvariant | (r.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase),
                    TimeSpan.FromMilliseconds(30));
            }
            catch (ArgumentException)
            {
                return false;
            }
            r.RxLiteral = lit;
            return true;
        }

        if (pat.StartsWith("||", StringComparison.Ordinal)) { r.HostAnchor = true; pat = pat.Substring(2); }
        else if (pat.StartsWith("|", StringComparison.Ordinal)) { r.StartAnchor = true; pat = pat.Substring(1); }
        if (pat.EndsWith("|", StringComparison.Ordinal)) { r.EndAnchor = true; pat = pat.Substring(0, pat.Length - 1); }
        if (!r.EndAnchor) pat = pat.TrimEnd('*');
        if (!r.HostAnchor && !r.StartAnchor) pat = pat.TrimStart('*');
        if (pat.Length == 0) pat = "*";
        r.Pattern = r.MatchCase ? pat : pat.ToLowerInvariant();
        return true;
    }

    /// <summary>Texto fijo que toda coincidencia debe contener (para descartar rápido); null si no hay uno seguro.</summary>
    private static string? RegexLiteral(string rx)
    {
        foreach (char ch in rx)
            if (ch == '|' || ch == '?' || ch == '*' || ch == '{') return null;

        string? best = null;
        var cur = new StringBuilder();
        bool cls = false, esc = false;
        for (int i = 0; i <= rx.Length; i++)
        {
            char ch = i < rx.Length ? rx[i] : '\0';
            bool alnum = false;
            if (i < rx.Length)
            {
                if (esc) esc = false;
                else if (ch == '\\') esc = true;
                else if (cls) { if (ch == ']') cls = false; }
                else if (ch == '[') cls = true;
                else alnum = IsAlnum(ch);
            }
            if (alnum) cur.Append(char.ToLowerInvariant(ch));
            else
            {
                if (cur.Length >= 3 && (best == null || cur.Length > best.Length)) best = cur.ToString();
                cur.Clear();
            }
        }
        return best;
    }

    // ═════════════ Fase 4: motor de red en Rust ═════════════

    /// <summary>Construye el motor Rust con exactamente las mismas lineas que recibio ParseNetwork.
    /// En modo "on" se liberan los indices de C# (no se duplica la memoria).</summary>
    private void AttachRust(HashSet<string> bad)
    {
        if (_rustCosLines != null)
        {
            string cos = _rustCosLines.ToString();
            _rustCosLines = null;
            _rustCos = RustCosFilter.TryBuild(cos);
            if (_rustCos != null && RustCore.Active)
            {
                // Los contadores se conservan para el estado del Escudo; los indices de C# se liberan.
                _hide.Clear(); _cosExc.Clear(); _globalExc.Clear(); _genClass.Clear(); _genId.Clear();
                _genOther.Clear(); _scr.Clear(); _scrExc.Clear(); _proc.Clear();
            }
        }
        if (_rustLines == null) return;
        string lines = _rustLines.ToString();
        _rustLines = null;
        _rust = RustNetFilter.TryBuild(lines, bad);
        if (_rust == null || !RustCore.Active) return;
        _managedNetCount = _important.Count + _block.Count + _allow.Count;
        _important = new RuleSet();
        _block = new RuleSet();
        _allow = new RuleSet();
        _pageRules.Clear();
    }

    // ═════════════ Consultas ═════════════

    /// <summary>Devuelve la regla que bloquea la petición, o null si debe pasar.</summary>
    public NetRule? ShouldBlock(string url, string pageHost, ReqType type)
    {
        var rust = _rust;
        if (rust == null) return ShouldBlockManaged(url, pageHost, type);
        if (RustCore.Active)
            return rust.TryShouldBlock(url, pageHost, (ushort)type, out var r) ? r : null; // fallo interno: deja pasar y queda registrado

        var managed = ShouldBlockManaged(url, pageHost, type);
        if (rust.TryShouldBlock(url, pageHost, (ushort)type, out var shadow) &&
            ((managed == null) != (shadow == null) || (managed != null && managed.Redirect != shadow!.Redirect)))
            RustCore.ReportMismatch("netfilter", $"tipo={type} csharp={(managed != null ? "bloquea" : "pasa")} rust={(shadow != null ? "bloquea" : "pasa")}");
        return managed;
    }

    /// <summary>Fase 12 · Solo para RustBench: consultas directas a cada motor, sin pasar por el modo.</summary>
    internal NetRule? BenchManaged(string url, string pageHost, ReqType type) => ShouldBlockManaged(url, pageHost, type);
    internal bool BenchHasRust => _rust != null;
    internal (bool Ok, NetRule? Rule) BenchRust(string url, string pageHost, ReqType type) =>
        _rust!.TryShouldBlock(url, pageHost, (ushort)type, out var r) ? (true, r) : (false, null);
    internal int BenchRustRules => _rust?.RuleCount ?? 0;

    private NetRule? ShouldBlockManaged(string url, string pageHost, ReqType type)
    {
        var c = new Ctx(url, pageHost, type);
        var imp = _important.Find(c);
        if (imp != null) return imp;
        var blk = _block.Find(c);
        if (blk == null) return null;
        return _allow.Find(c) != null ? null : blk;
    }

    /// <summary>V88 · Devuelve la regla $popup que bloquea esta ventana emergente, o null si puede abrirse.</summary>
    public NetRule? ShouldBlockPopup(string url, string openerHost) => ShouldBlock(url, openerHost, ReqType.Popup);

    public PageFlags GetPageFlags(string pageUrl, string pageHost)
    {
        var rust = _rust;
        if (rust == null) return GetPageFlagsManaged(pageUrl, pageHost);
        if (RustCore.Active) return rust.TryPageFlags(pageUrl, pageHost, out var f) ? f : PageFlags.None;
        var managed = GetPageFlagsManaged(pageUrl, pageHost);
        if (rust.TryPageFlags(pageUrl, pageHost, out var sf) && sf != managed)
            RustCore.ReportMismatch("pageflags", $"csharp={managed} rust={sf}");
        return managed;
    }

    private PageFlags GetPageFlagsManaged(string pageUrl, string pageHost)
    {
        if (_pageRules.Count == 0) return PageFlags.None;
        var c = new Ctx(pageUrl, pageHost, ReqType.Document);
        PageFlags f = PageFlags.None;
        foreach (var r in _pageRules)
            if (r.Matches(c)) f |= r.PageFlag;
        return f;
    }

    private static IEnumerable<string> Chain(string host)
    {
        int i = 0;
        while (true)
        {
            yield return i == 0 ? host : host.Substring(i);
            int dot = host.IndexOf('.', i);
            if (dot < 0) yield break;
            i = dot + 1;
        }
    }

    private HashSet<string> ExceptionsFor(string host)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (string h in Chain(host))
            if (_cosExc.TryGetValue(h, out var s)) set.UnionWith(s);
        return set;
    }

    /// <summary>Selectores a ocultar en esta página: los de su dominio y los genéricos complejos.</summary>
    public List<string> HostSelectors(string host, PageFlags flags)
    {
        var rust = _rustCos;
        if (rust == null) return HostSelectorsManaged(host, flags);
        if (RustCore.Active) return rust.Query(0, host, flags) ?? new List<string>();
        var managed = HostSelectorsManaged(host, flags);
        if (rust.Query(0, host, flags) is { } r && !r.SequenceEqual(managed))
            RustCore.ReportMismatch("cosmetic", $"selectores csharp={managed.Count} rust={r.Count}");
        return managed;
    }

    private List<string> HostSelectorsManaged(string host, PageFlags flags)
    {
        var result = new List<string>();
        if ((flags & (PageFlags.AllowAll | PageFlags.NoCosmetic)) != 0) return result;
        var exc = ExceptionsFor(host);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (string h in Chain(host))
            if (_hide.TryGetValue(h, out var l))
                foreach (string s in l)
                    if (!exc.Contains(s) && seen.Add(s)) result.Add(s);

        if ((flags & PageFlags.NoGeneric) == 0)
            foreach (string s in _genOther)
                if (!exc.Contains(s) && seen.Add(s)) result.Add(s);
        return result;
    }

    /// <summary>Selectores genéricos de clase/id que existen en la página. 'done' evita repetir los ya aplicados.</summary>
    public List<string> ClassIdSelectors(string host, IEnumerable<string> classes, IEnumerable<string> ids,
        PageFlags flags, HashSet<string> done)
    {
        var rust = _rustCos;
        if (rust == null) return ClassIdSelectorsManaged(host, classes, ids, flags, done);
        var cl = classes as IList<string> ?? classes.ToList();
        var il = ids as IList<string> ?? ids.ToList();
        var before = RustCore.Active ? null : new HashSet<string>(done, StringComparer.Ordinal);
        var candidates = rust.QueryClassIds(host, cl, il, flags);
        if (RustCore.Active) return candidates == null ? new List<string>() : candidates.Where(done.Add).ToList();

        var managed = ClassIdSelectorsManaged(host, cl, il, flags, done);
        if (candidates != null)
        {
            var seen = new HashSet<string>(before!, StringComparer.Ordinal);
            var r = candidates.Where(seen.Add).ToList();
            if (!r.SequenceEqual(managed)) RustCore.ReportMismatch("cosmetic", $"clases/ids csharp={managed.Count} rust={r.Count}");
        }
        return managed;
    }

    private List<string> ClassIdSelectorsManaged(string host, IEnumerable<string> classes, IEnumerable<string> ids,
        PageFlags flags, HashSet<string> done)
    {
        var result = new List<string>();
        if ((flags & (PageFlags.AllowAll | PageFlags.NoCosmetic | PageFlags.NoGeneric)) != 0) return result;
        var exc = ExceptionsFor(host);
        foreach (string c in classes)
        {
            if (!_genClass.Contains(c)) continue;
            string s = "." + c;
            if (!exc.Contains(s) && done.Add(s)) result.Add(s);
        }
        foreach (string i in ids)
        {
            if (!_genId.Contains(i)) continue;
            string s = "#" + i;
            if (!exc.Contains(s) && done.Add(s)) result.Add(s);
        }
        return result;
    }

    /// <summary>V88 · Filtros procedurales de este sitio (se aplican con ProceduralJs).</summary>
    public List<string> HostProcedural(string host, PageFlags flags)
    {
        var rust = _rustCos;
        if (rust == null) return HostProceduralManaged(host, flags);
        if (RustCore.Active) return rust.Query(2, host, flags) ?? new List<string>();
        var managed = HostProceduralManaged(host, flags);
        if (rust.Query(2, host, flags) is { } r && !r.SequenceEqual(managed))
            RustCore.ReportMismatch("procedural", $"csharp={managed.Count} rust={r.Count}");
        return managed;
    }

    private List<string> HostProceduralManaged(string host, PageFlags flags)
    {
        var result = new List<string>();
        if (_proc.Count == 0 || (flags & (PageFlags.AllowAll | PageFlags.NoCosmetic)) != 0) return result;
        var exc = ExceptionsFor(host);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string h in Chain(host))
            if (_proc.TryGetValue(h, out var l))
                foreach (string s in l)
                    if (!exc.Contains(s) && seen.Add(s))
                    {
                        result.Add(s);
                        if (result.Count >= 300) return result;
                    }
        return result;
    }

    public static string ProceduralJs(IReadOnlyList<string> selectors) =>
        ProceduralTemplate.Replace("__SELS__", JsonSerializer.Serialize(selectors));

    public bool HasScriptlets(string host)
    {
        var rust = _rustCos;
        if (rust == null) return HasScriptletsManaged(host);
        if (RustCore.Active) return rust.HasScriptlets(host) ?? false;
        bool managed = HasScriptletsManaged(host);
        if (rust.HasScriptlets(host) is bool r && r != managed) RustCore.ReportMismatch("scriptlets", $"tiene csharp={managed} rust={r}");
        return managed;
    }

    private bool HasScriptletsManaged(string host)
    {
        if (_scr.Count == 0) return false;
        if (_scr.ContainsKey("")) return true;
        foreach (string h in Chain(host))
            if (_scr.ContainsKey(h)) return true;
        return false;
    }

    /// <summary>Script que se ejecuta al crear cada documento de esta página (scriptlets de las listas).</summary>
    public string? ScriptletScript(string topHost)
    {
        var rust = _rustCos;
        if (rust == null) return ScriptletScriptManaged(topHost);
        string? fromRust = null;
        var calls = rust.Scriptlets(topHost);
        if (calls != null)
        {
            var sb = new StringBuilder();
            foreach (var c in calls)
                sb.Append("if(m(").Append(JsonSerializer.Serialize(c.host)).Append(")){try{S[")
                  .Append(JsonSerializer.Serialize(c.name)).Append("].apply(null,")
                  .Append(JsonSerializer.Serialize(c.args)).Append(")}catch(e){}}\n");
            fromRust = calls.Count == 0 ? null : ScriptletLib.Prefix + sb + ScriptletLib.Suffix;
        }
        if (RustCore.Active) return fromRust;
        string? managed = ScriptletScriptManaged(topHost);
        if (calls != null && fromRust != managed) RustCore.ReportMismatch("scriptlets", "el script generado difiere");
        return managed;
    }

    private string? ScriptletScriptManaged(string topHost)
    {
        var exc = new HashSet<string>(StringComparer.Ordinal);
        foreach (string h in Chain(topHost))
            if (_scrExc.TryGetValue(h, out var s)) exc.UnionWith(s);
        if (_scrExc.TryGetValue("", out var g)) exc.UnionWith(g);

        var sb = new StringBuilder();
        int n = 0;
        var keys = new List<string> { "" };
        keys.AddRange(Chain(topHost));
        foreach (string h in keys)
        {
            if (!_scr.TryGetValue(h, out var calls)) continue;
            foreach (var call in calls)
            {
                if (exc.Contains(call.Key)) continue;
                sb.Append("if(m(").Append(JsonSerializer.Serialize(h)).Append(")){try{S[")
                  .Append(JsonSerializer.Serialize(call.Name)).Append("].apply(null,")
                  .Append(JsonSerializer.Serialize(call.Args)).Append(")}catch(e){}}\n");
                if (++n >= 300) break;
            }
        }
        return n == 0 ? null : ScriptletLib.Prefix + sb + ScriptletLib.Suffix;
    }

    // ═════════════ Utilidades compartidas ═════════════

    public static bool IsAlnum(char ch) => (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9');

    private static readonly HashSet<string> SecondLevel = new(StringComparer.Ordinal)
    {
        "co", "com", "org", "net", "gov", "gob", "edu", "ac", "or", "ne", "go", "mil", "nom", "web", "info", "sch", "firm"
    };

    /// <summary>Dominio registrable aproximado (para saber si una petición es de tercero).</summary>
    public static string RegDomain(string host)
    {
        if (host.Length == 0) return host;
        string[] p = host.Split('.');
        if (p.Length <= 2) return host;
        if (p.All(x => x.Length > 0 && x.All(char.IsDigit))) return host; // dirección IP
        string last = p[p.Length - 1], second = p[p.Length - 2];
        if (last.Length == 2 && SecondLevel.Contains(second)) return p[p.Length - 3] + "." + second + "." + last;
        return second + "." + last;
    }

    /// <summary>CSS que oculta los selectores. ':is()' ignora los selectores inválidos sin romper el resto.</summary>
    public static string HideCss(IReadOnlyList<string> selectors)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < selectors.Count; i += 40)
        {
            int n = Math.Min(40, selectors.Count - i);
            sb.Append(":is(");
            for (int k = 0; k < n; k++)
            {
                if (k > 0) sb.Append(',');
                sb.Append(selectors[i + k]);
            }
            sb.Append("){display:none!important}\n");
        }
        return sb.ToString();
    }

    private const string ProceduralTemplate = """
        (() => {
          const sels = __SELS__;
          if (window.__zbProc) return;
          window.__zbProc = true;
          const OPS = /:(has-text|contains|-abp-contains|matches-css|upward|nth-ancestor|remove|style|xpath)\(/;
          const findClose = (s, i) => {
            let depth = 1;
            for (let k = i; k < s.length; k++) {
              const ch = s[k];
              if (ch === '\\') { k++; continue; }
              if (ch === '(') depth++;
              else if (ch === ')') { depth--; if (depth === 0) return k; }
            }
            return -1;
          };
          const parse = (s) => {
            let m = OPS.exec(s);
            if (!m) return null;
            const base = s.slice(0, m.index).trim();
            const ops = [];
            let rest = s.slice(m.index);
            for (let g = 0; rest.length && g < 12; g++) {
              m = OPS.exec(rest);
              if (!m) { ops.push({ n: 'css', a: rest }); break; }
              if (m.index > 0) ops.push({ n: 'css', a: rest.slice(0, m.index) });
              const a0 = m.index + m[0].length, e = findClose(rest, a0);
              if (e < 0) return null;
              ops.push({ n: m[1], a: rest.slice(a0, e) });
              rest = rest.slice(e + 1);
            }
            return { base, ops, done: new WeakSet() };
          };
          const textTest = (a) => {
            a = a.trim();
            if (a.length > 2 && a.charAt(0) === '/' && a.lastIndexOf('/') > 0) {
              const j = a.lastIndexOf('/');
              try { const re = new RegExp(a.slice(1, j), a.slice(j + 1)); return (t) => re.test(t); } catch (e) { return () => false; }
            }
            if (a.length > 1 && (a.charAt(0) === '"' || a.charAt(0) === "'") && a.charAt(a.length - 1) === a.charAt(0)) a = a.slice(1, -1);
            return (t) => t.indexOf(a) !== -1;
          };
          const cssTest = (a) => {
            const i = a.indexOf(':');
            if (i < 0) return null;
            const prop = a.slice(0, i).trim(), v = a.slice(i + 1).trim();
            let re;
            try {
              if (v.charAt(0) === '/' && v.lastIndexOf('/') > 0) { const j = v.lastIndexOf('/'); re = new RegExp(v.slice(1, j), v.slice(j + 1)); }
              else re = new RegExp('^' + v.replace(/[.+?^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*') + '$', 'i');
            } catch (e) { return null; }
            return (el) => { try { return re.test(getComputedStyle(el).getPropertyValue(prop)); } catch (e) { return false; } };
          };
          const rules = [];
          for (const s of sels) { try { const r = parse(s); if (r) rules.push(r); } catch (e) {} }
          const apply = (rule) => {
            const done = rule.done;
            let els;
            const first = rule.ops[0];
            try {
              if (first && first.n === 'xpath' && !rule.base) {
                els = [];
                const res = document.evaluate(first.a, document, null, XPathResult.ORDERED_NODE_SNAPSHOT_TYPE, null);
                for (let k = 0; k < res.snapshotLength && k < 2000; k++) { const n = res.snapshotItem(k); if (n && n.nodeType === 1) els.push(n); }
              } else {
                els = Array.from(document.querySelectorAll(rule.base || '*')).slice(0, 6000);
              }
            } catch (e) { return; }
            let action = 'hide', style = '';
            for (const op of rule.ops) {
              if (!els.length) return;
              switch (op.n) {
                case 'xpath': break;
                case 'has-text': case 'contains': case '-abp-contains': { const t = textTest(op.a); els = els.filter((el) => t(el.textContent || '')); break; }
                case 'matches-css': { const t = cssTest(op.a); els = t ? els.filter(t) : []; break; }
                case 'upward': case 'nth-ancestor': {
                  const a = op.a.trim();
                  if (/^\d+$/.test(a)) {
                    const n = parseInt(a, 10);
                    els = els.map((el) => { let x = el; for (let i = 0; i < n && x; i++) x = x.parentElement; return x; }).filter(Boolean);
                  } else {
                    els = els.map((el) => (el.parentElement ? el.parentElement.closest(a) : null)).filter(Boolean);
                  }
                  break;
                }
                case 'css': {
                  const c = op.a.trim();
                  if (!c || c.charAt(0) === '+' || c.charAt(0) === '~') { els = []; break; }
                  const out = new Set();
                  for (const el of els) { try { el.querySelectorAll(':scope ' + c).forEach((x) => out.add(x)); } catch (e) {} }
                  els = Array.from(out);
                  break;
                }
                case 'remove': action = 'remove'; break;
                case 'style': action = 'style'; style = op.a; break;
              }
            }
            for (const el of els) {
              if (done.has(el)) continue;
              done.add(el);
              try {
                if (action === 'remove') el.remove();
                else if (action === 'style') el.style.cssText += ';' + style;
                else el.style.setProperty('display', 'none', 'important');
              } catch (e) {}
            }
          };
          let runs = 0, pending = false;
          const run = () => { pending = false; if (++runs > 600) return; for (const r of rules) apply(r); };
          const sched = () => { if (!pending) { pending = true; setTimeout(run, 400); } };
          run();
          try { new MutationObserver(sched).observe(document.documentElement, { childList: true, subtree: true, characterData: true }); } catch (e) {}
        })()
        """;

    /// <summary>Clases e ids presentes en la página (se usa para aplicar solo los filtros genéricos que hacen falta).</summary>
    public const string CollectJs =
        "(()=>{const c=new Set(),i=new Set();const els=document.querySelectorAll('[class],[id]');const n=Math.min(els.length,6000);" +
        "for(let k=0;k<n;k++){const e=els[k];if(e.id)i.add(e.id);const cl=e.classList;if(cl)for(let j=0;j<cl.length;j++)c.add(cl[j]);}" +
        "return {c:[...c].slice(0,4000),i:[...i].slice(0,3000)};})()";

    /// <summary>Cada línea de CSS va en su propio elemento &lt;style&gt;, así una regla dañada no afecta a las demás.</summary>
    public static string InjectCssJs(string css) =>
        "(css=>{const root=document.head||document.documentElement;css.split('\\n').forEach(r=>{if(!r)return;" +
        "const s=document.createElement('style');s.className='__zb_cos';s.textContent=r;root.appendChild(s);});})(" +
        JsonSerializer.Serialize(css) + ")";
}

/// <summary>Biblioteca de scriptlets (subconjunto compatible con uBlock Origin / Brave).</summary>
internal static class ScriptletLib
{
    public const string Prefix = """
        (() => {
          const m = (d) => { const h = location.hostname; return d === '' || h === d || h.endsWith('.' + d); };
          const S = Object.create(null);
          const val = (v) => {
            switch (v) {
              case 'undefined': return undefined; case 'false': return false; case 'true': return true; case 'null': return null;
              case 'noopFunc': return function () {}; case 'trueFunc': return function () { return true; };
              case 'falseFunc': return function () { return false; };
              case 'emptyStr': case "''": return ''; case 'emptyArr': case '[]': return []; case 'emptyObj': case '{}': return {};
              case 'yes': return 'yes'; case 'no': return 'no';
            }
            if (/^-?\d+(\.\d+)?$/.test(v)) return Number(v);
            return v;
          };
          const isObj = (x) => x !== null && (typeof x === 'object' || typeof x === 'function');
          const trap = (path, onLeaf) => {
            const props = path.split('.');
            const walk = (owner, i) => {
              const p = props[i];
              if (i === props.length - 1) { onLeaf(owner, p); return; }
              const cur = owner[p];
              if (isObj(cur)) { walk(cur, i + 1); return; }
              let stored = cur;
              try {
                Object.defineProperty(owner, p, {
                  configurable: true,
                  get() { return stored; },
                  set(v) { stored = v; if (isObj(v)) walk(v, i + 1); }
                });
              } catch (e) {}
            };
            walk(window, 0);
          };
          S['set-constant'] = (path, v) => {
            const x = val(v);
            trap(path, (o, p) => { try { Object.defineProperty(o, p, { configurable: true, get() { return x; }, set() {} }); } catch (e) {} });
          };
          S['abort-on-property-read'] = (path) => {
            trap(path, (o, p) => { try { Object.defineProperty(o, p, { configurable: true, get() { throw new ReferenceError('zb'); }, set() {} }); } catch (e) {} });
          };
          S['abort-on-property-write'] = (path) => {
            trap(path, (o, p) => {
              let cur = o[p];
              try { Object.defineProperty(o, p, { configurable: true, get() { return cur; }, set() { throw new ReferenceError('zb'); } }); } catch (e) {}
            });
          };
          S['json-prune'] = (prune, needle) => {
            const paths = (prune || '').split(/\s+/).filter(Boolean);
            const needles = (needle || '').split(/\s+/).filter(Boolean);
            if (!paths.length) return;
            const resolve = (root, path, out) => {
              const parts = path.split('.');
              const walk = (o, i) => {
                if (o === null || typeof o !== 'object') return;
                const k = parts[i], last = i === parts.length - 1;
                if (k === '[]' || k === '*') {
                  const keys = k === '*' ? Object.keys(o) : (Array.isArray(o) ? Array.from(o.keys()) : []);
                  for (const kk of keys) { if (last) out.push([o, kk]); else walk(o[kk], i + 1); }
                } else if (k in o) { if (last) out.push([o, k]); else walk(o[k], i + 1); }
              };
              walk(root, 0);
            };
            const prunePass = (o) => {
              if (!o || typeof o !== 'object') return o;
              for (const n of needles) { const out = []; resolve(o, n, out); if (!out.length) return o; }
              for (const p of paths) { const out = []; resolve(o, p, out); for (const [par, key] of out) { try { delete par[key]; } catch (e) {} } }
              return o;
            };
            const jp = JSON.parse;
            JSON.parse = function () { const r = jp.apply(this, arguments); try { return prunePass(r); } catch (e) { return r; } };
            if (window.Response && Response.prototype.json) {
              const rj = Response.prototype.json;
              Response.prototype.json = function () { return rj.apply(this, arguments).then(prunePass); };
            }
          };


          const toRe = (s) => {
            s = (s === undefined || s === null) ? '' : String(s);
            let neg = false;
            if (s.charAt(0) === '!') { neg = true; s = s.slice(1); }
            let re = null;
            if (s.length > 2 && s.charAt(0) === '/' && s.lastIndexOf('/') > 0) {
              const i = s.lastIndexOf('/');
              try { re = new RegExp(s.slice(1, i), s.slice(i + 1)); } catch (e) { re = null; }
            }
            return (t) => {
              t = String(t);
              const r = s === '' ? true : (re ? re.test(t) : t.indexOf(s) !== -1);
              return neg ? !r : r;
            };
          };
          const findDesc = (o, p) => {
            for (let x = o; x !== null && x !== undefined; x = Object.getPrototypeOf(x)) {
              const d = Object.getOwnPropertyDescriptor(x, p);
              if (d) return d;
            }
            return undefined;
          };
          const guard = (path, check) => {
            trap(path, (o, p) => {
              const d = findDesc(o, p);
              const g = d && d.get, st = d && d.set;
              let cur = d && 'value' in d ? d.value : undefined;
              try {
                Object.defineProperty(o, p, {
                  configurable: true,
                  get() { check(); return g ? g.call(this) : cur; },
                  set(v) { check(); if (st) st.call(this, v); else cur = v; }
                });
              } catch (e) {}
            });
          };
          const fakeWin = () => ({
            closed: false, focus() {}, blur() {}, close() {}, postMessage() {}, location: { href: '' }, document: {}
          });
          S['no-window-open-if'] = (pattern, delay, decoy) => {
            const test = toRe(pattern);
            const orig = window.open;
            if (typeof orig !== 'function') return;
            window.open = new Proxy(orig, {
              apply(target, self, args) {
                let hay = '';
                try { hay = Array.prototype.map.call(args, String).join(' '); } catch (e) {}
                if (!test(hay)) return Reflect.apply(target, self, args);
                return decoy ? fakeWin() : null;
              }
            });
          };
          S['abort-current-script'] = (path, needle) => {
            const test = needle ? toRe(needle) : null;
            const magic = 'zb' + Math.random().toString(36).slice(2);
            const mine = document.currentScript;
            const check = () => {
              const e = document.currentScript;
              if (!(e instanceof HTMLScriptElement) || e === mine) return;
              if (test !== null && !test(e.src ? e.src + ' ' + e.textContent : e.textContent)) return;
              throw new ReferenceError(magic);
            };
            const prev = window.onerror;
            window.onerror = function (msg) {
              if (typeof msg === 'string' && msg.indexOf(magic) !== -1) return true;
              return typeof prev === 'function' ? prev.apply(this, arguments) : false;
            };
            guard(path, check);
          };
          S['abort-on-stack-trace'] = (path, needle) => {
            const test = toRe(needle);
            guard(path, () => { if (test(new Error().stack || '')) throw new ReferenceError('zb'); });
          };
          const onDom = (fn, stay) => {
            let pending = false;
            const run = () => { pending = false; try { fn(); } catch (e) {} };
            const sched = () => { if (!pending) { pending = true; setTimeout(run, 80); } };
            const start = () => {
              run();
              try {
                const mo = new MutationObserver(sched);
                mo.observe(document.documentElement, { childList: true, subtree: true, attributes: true });
                if (!stay) setTimeout(() => mo.disconnect(), 15000);
              } catch (e) {}
            };
            if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true });
            else start();
          };
          const names = (v) => String(v || '').split('|').map((x) => x.trim()).filter(Boolean);
          S['remove-attr'] = (attrs, selector, behavior) => {
            const list = names(attrs);
            if (!list.length) return;
            const sel = selector || list.map((n) => '[' + n + ']').join(',');
            onDom(() => {
              document.querySelectorAll(sel).forEach((el) => list.forEach((n) => { if (el.hasAttribute(n)) el.removeAttribute(n); }));
            }, /stay/.test(behavior || ''));
          };
          S['remove-class'] = (classes, selector, behavior) => {
            const list = names(classes);
            if (!list.length) return;
            const sel = selector || list.map((n) => '.' + n).join(',');
            onDom(() => {
              document.querySelectorAll(sel).forEach((el) => list.forEach((n) => { if (el.classList.contains(n)) el.classList.remove(n); }));
            }, /stay/.test(behavior || ''));
          };
          const src = (f) => {
            try {
              if (typeof f === 'function') return Function.prototype.toString.call(f);
              if (f && typeof f.handleEvent === 'function') return Function.prototype.toString.call(f.handleEvent);
              return String(f);
            } catch (e) { return ''; }
          };
          S['prevent-addEventListener'] = (type, handler) => {
            if (!type && !handler) return;
            const tt = toRe(type), th = toRe(handler);
            const orig = EventTarget.prototype.addEventListener;
            EventTarget.prototype.addEventListener = function (t, h) {
              try { if (tt(t) && th(src(h))) return; } catch (e) {}
              return orig.apply(this, arguments);
            };
          };
          const defuseTimer = (name) => (needle, delay) => {
            const noNeedle = needle === undefined || needle === '';
            const noDelay = delay === undefined || delay === '';
            if (noNeedle && noDelay) return;
            const tn = toRe(needle);
            const dneg = !noDelay && String(delay).charAt(0) === '!';
            const dwant = noDelay ? '' : (dneg ? String(delay).slice(1) : String(delay));
            const orig = window[name];
            if (typeof orig !== 'function') return;
            window[name] = function (fn, d) {
              let hit = tn(src(fn));
              if (hit && !noDelay) { const eq = String(d) === dwant; hit = dneg ? !eq : eq; }
              if (hit) return 0;
              return orig.apply(this, arguments);
            };
          };
          S['prevent-setTimeout'] = defuseTimer('setTimeout');
          S['prevent-setInterval'] = defuseTimer('setInterval');
          S['disable-newtab-links'] = () => {
            document.addEventListener('click', (ev) => {
              try {
                for (let t = ev.target; t; t = t.parentNode) {
                  if (t.localName === 'a' && t.hasAttribute('target')) { ev.stopPropagation(); ev.preventDefault(); break; }
                }
              } catch (e) {}
            }, true);
          };

        """;

    public const string Suffix = "})();";
}
