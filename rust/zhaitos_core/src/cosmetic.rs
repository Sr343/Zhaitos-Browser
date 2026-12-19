//! Fase 7: filtros cosmeticos, procedurales y scriptlets (antes `AdEngine.TryCosmetic` y consultas).
//! Rust guarda e indexa las reglas y responde que selectores/scriptlets tocan en cada sitio;
//! C# sigue generando el CSS/JS que se inyecta en WebView2.
use serde::Serialize;
use std::collections::{HashMap, HashSet};

use crate::netfilter::page;

const UNSUPPORTED_SEL: [&str; 19] = [":has-text(", ":-abp-", ":xpath(", ":matches-", ":min-text-length(", ":upward(",
    ":nth-ancestor(", ":others(", ":remove(", ":style(", ":watch-attr(", ":contains(", "::", "{", "}", ":-js(", ":shadow(",
    "^responseheader(", "<"];
const PROC_OPS: [&str; 9] = [":has-text(", ":-abp-contains(", ":contains(", ":matches-css(", ":upward(", ":nth-ancestor(",
    ":remove(", ":style(", ":xpath("];
const PROC_BAD: [&str; 18] = [":min-text-length(", ":others(", ":watch-attr(", ":matches-css-before(", ":matches-css-after(",
    ":matches-attr(", ":matches-path(", ":matches-media(", ":matches-property(", ":shadow(", ":-js(", "^responseheader(",
    "::", "{", "}", "<", ":-abp-has(", ":-abp-properties("];
const NEEDS_FIRST_ARG: [&str; 8] = ["set-constant", "abort-on-property-read", "abort-on-property-write", "json-prune",
    "abort-current-script", "abort-on-stack-trace", "remove-attr", "remove-class"];
const MAX_SELECTOR: usize = 500;
const MAX_GENERIC_OTHER: usize = 4000;
const MAX_PROCEDURAL: usize = 300;
const MAX_SCRIPTLETS: usize = 300;

fn canonical_scriptlet(name: &str) -> Option<&'static str> {
    Some(match name {
        "set-constant" | "set" => "set-constant",
        "abort-on-property-read" | "aopr" => "abort-on-property-read",
        "abort-on-property-write" | "aopw" => "abort-on-property-write",
        "json-prune" => "json-prune",
        "no-window-open-if" | "nowoif" | "window.open-defuser" => "no-window-open-if",
        "abort-current-script" | "acs" | "abort-current-inline-script" | "acis" => "abort-current-script",
        "abort-on-stack-trace" | "aost" => "abort-on-stack-trace",
        "remove-attr" | "ra" => "remove-attr",
        "remove-class" | "rc" => "remove-class",
        "prevent-addeventlistener" | "addeventlistener-defuser" | "aeld" => "prevent-addEventListener",
        "prevent-settimeout" | "no-settimeout-if" | "settimeout-defuser" | "nostif" => "prevent-setTimeout",
        "prevent-setinterval" | "no-setinterval-if" | "setinterval-defuser" | "nosiif" => "prevent-setInterval",
        "disable-newtab-links" => "disable-newtab-links",
        _ => return None,
    })
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Scriptlet { pub name: &'static str, pub args: Vec<String> }

impl Scriptlet {
    fn key(&self) -> String {
        let mut k = self.name.to_string();
        for a in &self.args { k.push('|'); k.push_str(a); }
        k
    }
}

/// Llamada lista para inyectar: dominio de la regla ("" = generica), nombre y argumentos.
#[derive(Debug, Serialize, PartialEq)]
pub struct ScriptletUse<'a> { pub host: &'a str, pub name: &'static str, pub args: &'a [String] }

pub fn parse_scriptlet(inner: &str) -> Option<Scriptlet> {
    let mut args = Vec::new();
    let mut cur = String::new();
    let mut it = inner.chars().peekable();
    while let Some(ch) = it.next() {
        if ch == '\\' && it.peek() == Some(&',') { cur.push(','); it.next(); }
        else if ch == ',' { args.push(cur.trim().to_string()); cur.clear(); }
        else { cur.push(ch); }
    }
    args.push(cur.trim().to_string());

    let mut name = args.remove(0).to_lowercase();
    if name.ends_with(".js") { name.truncate(name.len() - 3); }
    let canonical = canonical_scriptlet(&name)?;
    if args.len() > 6 { return None; }
    if NEEDS_FIRST_ARG.contains(&canonical) && args.first().map_or(true, |a| a.is_empty()) { return None; }
    if args.len() == 1 && args[0].is_empty() { args.clear(); }
    Some(Scriptlet { name: canonical, args })
}

fn balanced(sel: &str) -> bool {
    let mut stack = Vec::new();
    let mut quote: Option<char> = None;
    let mut it = sel.chars();
    while let Some(ch) = it.next() {
        if ch == '\\' { it.next(); continue; }
        if let Some(q) = quote { if ch == q { quote = None; } continue; }
        match ch {
            '"' | '\'' => quote = Some(ch),
            '(' | '[' => stack.push(ch),
            ')' => if stack.pop() != Some('(') { return false; },
            ']' => if stack.pop() != Some('[') { return false; },
            _ => {}
        }
    }
    stack.is_empty() && quote.is_none()
}

fn len_ok(sel: &str) -> bool { let n = sel.encode_utf16().count(); n > 0 && n <= MAX_SELECTOR }

fn is_procedural(sel: &str) -> bool {
    len_ok(sel) && PROC_OPS.iter().any(|o| sel.contains(o)) && !PROC_BAD.iter().any(|b| sel.contains(b)) && balanced(sel)
}

fn selector_ok(sel: &str) -> bool {
    len_ok(sel) && !UNSUPPORTED_SEL.iter().any(|b| sel.contains(b)) && balanced(sel)
}

fn simple_name(s: &str) -> bool {
    !s.is_empty() && s.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'_' || b == b'-')
}

/// host, luego cada sufijo tras un punto (igual que `AdEngine.Chain`).
fn chain(host: &str) -> impl Iterator<Item = &str> {
    std::iter::once(host).chain(host.match_indices('.').map(move |(i, _)| &host[i + 1..]))
}

#[derive(Default)]
pub struct CosEngine {
    hide: HashMap<String, Vec<String>>,
    cos_exc: HashMap<String, HashSet<String>>,
    global_exc: HashSet<String>,
    gen_class: HashSet<String>,
    gen_id: HashSet<String>,
    gen_other: Vec<String>,
    scr: HashMap<String, Vec<Scriptlet>>,
    scr_exc: HashMap<String, HashSet<String>>,
    procedural: HashMap<String, Vec<String>>,
    pub cosmetic_count: u32,
    pub scriptlet_count: u32,
    pub procedural_count: u32,
    pub skipped: HashMap<String, u32>,
}

impl CosEngine {
    /// `lines`: las lineas que C# reconocio como cosmeticas (ya sin comentarios ni condicionales).
    pub fn build<'a>(lines: impl Iterator<Item = &'a str>) -> Self {
        let mut e = CosEngine::default();
        for l in lines {
            let l = l.trim();
            if !l.is_empty() { e.try_cosmetic(l); }
        }
        e.finish();
        e
    }

    fn skip(&mut self, why: String) { *self.skipped.entry(why).or_default() += 1; }

    fn finish(&mut self) {
        for g in &self.global_exc {
            if g.len() > 1 && g.starts_with('.') { self.gen_class.remove(&g[1..]); }
            else if g.len() > 1 && g.starts_with('#') { self.gen_id.remove(&g[1..]); }
        }
        let exc = &self.global_exc;
        self.gen_other.retain(|s| !exc.contains(s));
    }

    pub fn try_cosmetic(&mut self, line: &str) -> bool {
        let b = line.as_bytes();
        let (mut idx, mut len, mut kind) = (None, 0usize, b'#');
        for i in 0..b.len().saturating_sub(1) {
            if b[i] != b'#' { continue; }
            let n1 = b[i + 1];
            if n1 == b'#' { idx = Some(i); len = 2; kind = b'#'; break; }
            if i + 2 < b.len() && b[i + 2] == b'#' && matches!(n1, b'@' | b'?' | b'$' | b'%') {
                idx = Some(i); len = 3; kind = if n1 == b'@' { b'@' } else { b'x' }; break;
            }
            if i + 3 < b.len() && n1 == b'@' && b[i + 3] == b'#' && matches!(b[i + 2], b'?' | b'$' | b'%') {
                idx = Some(i); len = 4; kind = b'x'; break;
            }
        }
        let Some(idx) = idx else { return false };
        let doms = &line[..idx];
        if !doms.bytes().all(|c| c.is_ascii_alphanumeric() || matches!(c, b'.' | b',' | b'~' | b'*' | b'-' | b'_')) { return false; }
        if kind == b'x' { return true; }

        let sel = line[idx + len..].trim();
        if sel.is_empty() { return true; }

        let (mut hosts, mut negs) = (Vec::new(), Vec::new());
        for raw in doms.split(',') {
            let d = raw.trim().to_ascii_lowercase();
            if d.is_empty() { continue; }
            if d.contains('*') { return true; }
            match d.strip_prefix('~') { Some(n) => negs.push(n.to_string()), None => hosts.push(d) }
        }

        if sel.starts_with("+js(") && sel.ends_with(')') && sel.len() >= 5 {
            let inner = &sel[4..sel.len() - 1];
            let Some(call) = parse_scriptlet(inner) else {
                let name = inner.split(',').next().unwrap_or(inner).trim();
                self.skip(format!("+js {name}"));
                return true;
            };
            let targets = if hosts.is_empty() { vec![String::new()] } else { hosts };
            for h in targets {
                if kind == b'@' { self.scr_exc.entry(h).or_default().insert(call.key()); }
                else { self.scr.entry(h).or_default().push(call.clone()); self.scriptlet_count += 1; }
            }
            return true;
        }

        if is_procedural(sel) {
            if hosts.is_empty() { self.skip("filtro procedural generico".into()); return true; }
            if kind == b'@' {
                for h in hosts { self.cos_exc.entry(h).or_default().insert(sel.to_string()); }
                return true;
            }
            for h in hosts { self.procedural.entry(h).or_default().push(sel.to_string()); }
            self.procedural_count += 1;
            return true;
        }

        if !selector_ok(sel) { self.skip("selector no soportado".into()); return true; }

        if kind == b'@' {
            if hosts.is_empty() { self.global_exc.insert(sel.to_string()); }
            else { for h in hosts { self.cos_exc.entry(h).or_default().insert(sel.to_string()); } }
            return true;
        }

        self.cosmetic_count += 1;
        if !hosts.is_empty() {
            for h in hosts { self.hide.entry(h).or_default().push(sel.to_string()); }
            return true;
        }
        for n in negs { self.cos_exc.entry(n).or_default().insert(sel.to_string()); }
        if let Some(c) = sel.strip_prefix('.').filter(|c| simple_name(c)) { self.gen_class.insert(c.to_string()); }
        else if let Some(i) = sel.strip_prefix('#').filter(|i| simple_name(i)) { self.gen_id.insert(i.to_string()); }
        else if self.gen_other.len() < MAX_GENERIC_OTHER { self.gen_other.push(sel.to_string()); }
        true
    }

    fn exceptions_for(&self, host: &str) -> HashSet<&str> {
        chain(host).filter_map(|h| self.cos_exc.get(h)).flatten().map(String::as_str).collect()
    }

    pub fn host_selectors(&self, host: &str, flags: u8) -> Vec<&str> {
        if flags & (page::ALLOW_ALL | page::NO_COSMETIC) != 0 { return Vec::new(); }
        let exc = self.exceptions_for(host);
        let mut seen = HashSet::new();
        let specific = chain(host).filter_map(|h| self.hide.get(h)).flatten().map(String::as_str);
        let generic = self.gen_other.iter().map(String::as_str).filter(|_| flags & page::NO_GENERIC == 0);
        specific.chain(generic).filter(|s| !exc.contains(s) && seen.insert(*s)).collect()
    }

    /// Selectores genericos de clase/id presentes en la pagina. C# filtra los ya aplicados.
    pub fn class_id_selectors(&self, host: &str, classes: &[String], ids: &[String], flags: u8) -> Vec<String> {
        if flags & (page::ALLOW_ALL | page::NO_COSMETIC | page::NO_GENERIC) != 0 { return Vec::new(); }
        let exc = self.exceptions_for(host);
        let c = classes.iter().filter(|c| self.gen_class.contains(*c)).map(|c| format!(".{c}"));
        let i = ids.iter().filter(|i| self.gen_id.contains(*i)).map(|i| format!("#{i}"));
        c.chain(i).filter(|s| !exc.contains(s.as_str())).collect()
    }

    pub fn host_procedural(&self, host: &str, flags: u8) -> Vec<&str> {
        if self.procedural.is_empty() || flags & (page::ALLOW_ALL | page::NO_COSMETIC) != 0 { return Vec::new(); }
        let exc = self.exceptions_for(host);
        let mut seen = HashSet::new();
        chain(host).filter_map(|h| self.procedural.get(h)).flatten().map(String::as_str)
            .filter(|s| !exc.contains(s) && seen.insert(*s)).take(MAX_PROCEDURAL).collect()
    }

    pub fn has_scriptlets(&self, host: &str) -> bool {
        !self.scr.is_empty() && (self.scr.contains_key("") || chain(host).any(|h| self.scr.contains_key(h)))
    }

    /// Mismo recorrido y limite que `AdEngine.ScriptletScript` (incluida su forma de cortar en 300).
    pub fn scriptlets_for(&self, top_host: &str) -> Vec<ScriptletUse<'_>> {
        let mut exc: HashSet<&str> = chain(top_host).filter_map(|h| self.scr_exc.get(h)).flatten().map(String::as_str).collect();
        if let Some(g) = self.scr_exc.get("") { exc.extend(g.iter().map(String::as_str)); }
        let mut out = Vec::new();
        for (key, calls) in std::iter::once("").chain(chain(top_host)).filter_map(|h| self.scr.get_key_value(h)) {
            for call in calls {
                if exc.contains(call.key().as_str()) { continue; }
                out.push(ScriptletUse { host: key.as_str(), name: call.name, args: &call.args });
                if out.len() >= MAX_SCRIPTLETS { break; }
            }
        }
        out
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn engine(lines: &str) -> CosEngine { CosEngine::build(lines.lines()) }

    #[test]
    fn ocultar_por_sitio_y_genericos() {
        let e = engine("ejemplo.com##.banner\n##.ad-box\n##div[id^=\"ad\"]\nejemplo.com#@#div[id^=\"ad\"]\n~libre.org##.promo");
        assert_eq!(e.host_selectors("www.ejemplo.com", 0), vec![".banner"]);
        assert_eq!(e.host_selectors("otro.com", 0), vec!["div[id^=\"ad\"]"]);
        assert!(e.host_selectors("otro.com", page::NO_COSMETIC).is_empty());
        assert!(e.host_selectors("otro.com", page::NO_GENERIC).is_empty());
        let cls = vec!["ad-box".to_string(), "promo".to_string(), "normal".to_string()];
        assert_eq!(e.class_id_selectors("otro.com", &cls, &[], 0), vec![".ad-box", ".promo"]);
        assert_eq!(e.class_id_selectors("libre.org", &cls, &[], 0), vec![".ad-box"], "~libre.org excluye .promo");
    }

    #[test]
    fn excepcion_global_quita_generico() {
        let e = engine("##.sponsor\n#@#.sponsor");
        assert!(e.class_id_selectors("x.com", &["sponsor".into()], &[], 0).is_empty());
    }

    #[test]
    fn procedurales_y_no_soportados() {
        let e = engine("a.com##div:has-text(Publicidad)\n##p:has-text(x)\nb.com##div:style(color:red)\nc.com##a{b}\nd.com##div[unclosed");
        assert_eq!(e.host_procedural("www.a.com", 0), vec!["div:has-text(Publicidad)"]);
        assert_eq!(e.skipped.get("filtro procedural generico"), Some(&1));
        assert_eq!(e.skipped.get("selector no soportado"), Some(&2), "{{}} y corchete sin cerrar; :style( es procedural");
    }

    #[test]
    fn scriptlets_alias_excepciones_y_orden() {
        let e = engine("a.com##+js(aopr, adsbygoogle)\n##+js(nowoif)\na.com#@#+js(nowoif)\nb.com##+js(set, x\\, y, 1)\nx.com##+js(desconocido)\nx.com##+js(set)");
        assert!(e.has_scriptlets("sub.a.com"));
        let calls = e.scriptlets_for("sub.a.com");
        assert_eq!(calls.len(), 1, "nowoif generico esta exceptuado en a.com");
        assert_eq!((calls[0].host, calls[0].name, calls[0].args), ("a.com", "abort-on-property-read", &["adsbygoogle".to_string()][..]));
        let b = e.scriptlets_for("b.com");
        assert_eq!(b[0].name, "no-window-open-if");
        assert_eq!(b[1].args, &["x, y".to_string(), "1".to_string()][..]);
        assert_eq!(e.skipped.get("+js desconocido"), Some(&1));
        assert_eq!(e.skipped.get("+js set"), Some(&1), "set sin argumento no sirve");
    }

    #[test]
    fn lineas_ignoradas() {
        let mut e = CosEngine::default();
        assert!(!e.try_cosmetic("||ads.com^"));
        assert!(e.try_cosmetic("a.com#?#div:has(x)"), "extendidos se reconocen pero se ignoran");
        assert!(e.try_cosmetic("*.com##.x"), "comodin de dominio: se ignora");
        assert!(!e.try_cosmetic("a b##.x"), "dominio invalido: no es cosmetico");
        assert_eq!(e.cosmetic_count, 0);
    }
}
